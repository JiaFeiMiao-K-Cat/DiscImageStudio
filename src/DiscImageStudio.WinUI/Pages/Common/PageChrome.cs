using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DiscImageStudio.WinUI.Pages.Common;

/// <summary>WinUI ports of the WPF page building blocks shared by the workspace pages:
/// PageHeader with its StageBar, SectionCard, SourceChip, PathField, HelpHint,
/// InterleaveToggle and DvdReadCompatibilityToggle.</summary>
internal static class PageChrome
{
    internal static readonly Thickness PagePadding = new(32, 20, 32, 32);

    private static readonly (Workspace Workspace, string Key)[] Stages =
    [
        (Workspace.Design, "Xaml.Design"),
        (Workspace.Export, "Xaml.Export"),
        (Workspace.Burn, "Xaml.Burn"),
        (Workspace.Preview, "Xaml.Preview"),
        (Workspace.Calibration, "Xaml.Calibration"),
    ];

    internal static SolidColorBrush Transparent => new(Microsoft.UI.Colors.Transparent);

    internal static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    internal static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Ui.Brush("TextFillColorSecondaryBrush"),
    };

    internal static TextBlock FieldLabel(string text, double bottom = 6) => new()
    {
        Text = text,
        FontSize = 13,
        Margin = new Thickness(0, 0, 0, bottom),
        Foreground = Ui.Brush("TextFillColorSecondaryBrush"),
    };

    internal static TextBlock CardTitle(string text) => new() { Text = text, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    internal static Border Card(UIElement child, double padding = 20) => new()
    {
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),
        Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
        Child = child,
    };

    /// <summary>The WPF SectionCard: an optional icon and title over the body.</summary>
    internal static Border Section(string header, PackIconLucideKind? icon, UIElement body, double bottom = 24)
    {
        var stack = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 16) };
        if (icon is { } kind)
        {
            FrameworkElement glyph = Ui.Icon(kind, 15, Ui.Brush("TextFillColorSecondaryBrush"));
            glyph.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(glyph);
        }
        TextBlock title = CardTitle(header);
        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);
        stack.Children.Add(head);
        stack.Children.Add(body);
        Border card = Card(stack);
        card.Margin = new Thickness(0, 0, 0, bottom);
        return card;
    }

    /// <summary>The WPF HelpHint: a 20px "?" whose soft accent ring and glyph light up on
    /// hover or keyboard focus, both eased over Motion.Fast (the glyph cross-fades from the
    /// secondary to the primary colour). It is a tab stop with a hand cursor; the sentence is
    /// its tooltip, shown after 150 ms on hover and at once when the hint takes keyboard focus.</summary>
    internal static ContentControl HelpHint(string text)
    {
        var circle = new Border { CornerRadius = new CornerRadius(10), Background = Ui.Brush("AccentFillColorTertiaryBrush"), Opacity = 0 };
        TextBlock Glyph(string brush) => new()
        {
            Text = "?",
            FontSize = 14,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ui.Brush(brush),
            IsHitTestVisible = false,
        };
        TextBlock idle = Glyph("TextFillColorSecondaryBrush");
        TextBlock lit = Glyph("TextFillColorPrimaryBrush");
        lit.Opacity = 0;
        var grid = new Grid { Width = 20, Height = 20, Background = Transparent };
        grid.Children.Add(circle);
        grid.Children.Add(idle);
        grid.Children.Add(lit);
        var root = new HandContent
        {
            Content = grid,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(10),
        };
        var tip = new ToolTip { Content = text };
        ToolTipService.SetToolTip(root, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, text);
        var hover = new FrameClock(0, value =>
        {
            circle.Opacity = value * 0.35;
            lit.Opacity = value;
            idle.Opacity = 1 - value;
        });
        bool pointer = false, focused = false;
        void Update() => hover.Run(pointer || focused ? 1 : 0, StudioTiming.Fast, StudioTiming.EaseOut);
        root.PointerEntered += (_, _) => { pointer = true; Update(); };
        root.PointerExited += (_, _) => { pointer = false; Update(); };
        root.GotFocus += (_, _) =>
        {
            focused = root.FocusState == FocusState.Keyboard;
            Update();
            if (focused) tip.IsOpen = true;
        };
        root.LostFocus += (_, _) => { focused = false; tip.IsOpen = false; Update(); };
        return root;
    }

    /// <summary>WPF ExpanderAutoScroll: once an expander has opened and its body is measured,
    /// the nearest scroll viewer brings the header to the top (4 px above it), so content
    /// that opened below the fold is actually seen.</summary>
    internal static T AutoScroll<T>(T expander) where T : Expander
    {
        expander.Expanding += (_, _) =>
        {
            void OnLayout(object? sender, object e)
            {
                expander.LayoutUpdated -= OnLayout;
                expander.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (!expander.IsExpanded) return;
                    DependencyObject? node = VisualTreeHelper.GetParent(expander);
                    while (node is not null and not ScrollViewer) node = VisualTreeHelper.GetParent(node);
                    if (node is not ScrollViewer scroller || scroller.ScrollableHeight <= 0) return;
                    double top = expander.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y + scroller.VerticalOffset;
                    scroller.ChangeView(null, Math.Max(0, top - 4), null, !StudioTiming.Enabled);
                });
            }
            expander.LayoutUpdated += OnLayout;
        };
        return expander;
    }

    /// <summary>A content control that shows the hand cursor (WPF Cursor="Hand").</summary>
    internal sealed class HandContent : ContentControl
    {
        internal HandContent() => ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
    }

    /// <summary>The WPF StageBar: design → export → burn | preview → calibration. The dot and
    /// readable label mark the current stage; every stage is clickable.</summary>
    internal static StackPanel StageBar(Workspace current, IRelayCommand<Workspace> navigate)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 10, 0, 0) };
        foreach ((Workspace workspace, string key) in Stages)
        {
            if (workspace == Workspace.Preview)
                bar.Children.Add(new Rectangle { Width = 1, Height = 14, Fill = Ui.Brush("DividerStrokeColorDefaultBrush"), Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            bool isCurrent = workspace == current || workspace == Workspace.Calibration && current == Workspace.CalibrationBurn;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = Ui.Brush(isCurrent ? "AccentFillColorDefaultBrush" : "TextFillColorTertiaryBrush"),
            });
            content.Children.Add(new TextBlock
            {
                Text = L.T(key),
                FontSize = 13,
                Margin = new Thickness(7, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = isCurrent ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = Ui.Brush(isCurrent ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush"),
            });
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(8, 4, 8, 4),
                MinWidth = 0,
                MinHeight = 0,
                Background = Transparent,
                BorderThickness = new Thickness(0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.T(key));
            Workspace target = workspace;
            button.Click += (_, _) => navigate.Execute(target);
            bar.Children.Add(button);
        }
        return bar;
    }

    /// <summary>The WPF PageHeader: title, family badge, hint hotspot, the stage rail and the
    /// right-aligned "next step" slot. <paramref name="current"/> is read on every rebuild so
    /// pages whose workspace varies (the burn page) keep the right stage marked.</summary>
    internal static Grid PageHeader(Binder bind, string title, string? hint, IRelayCommand<Workspace> navigate,
        Func<Workspace> current, Func<bool> showStages, UIElement? actions,
        INotifyPropertyChanged? badgeSource = null, Func<string>? badge = null, params string[] badgeProperties)
    {
        var root = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        var titleText = new TextBlock { Text = title, FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        titleRow.Children.Add(titleText);
        var badgeText = new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var badgeChip = new Border
        {
            Margin = new Thickness(10, 0, 0, 6),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
            Child = badgeText,
            Visibility = Visibility.Collapsed,
        };
        titleRow.Children.Add(badgeChip);
        if (badgeSource is not null && badge is not null)
            bind.On(badgeSource, () =>
            {
                badgeText.Text = badge();
                Show(badgeChip, !string.IsNullOrWhiteSpace(badgeText.Text));
            }, badgeProperties);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            FrameworkElement spot = HelpHint(hint);
            spot.Margin = new Thickness(10, 0, 0, 7);
            spot.VerticalAlignment = VerticalAlignment.Bottom;
            titleRow.Children.Add(spot);
        }
        top.Children.Add(titleRow);
        if (actions is FrameworkElement slot)
        {
            slot.VerticalAlignment = VerticalAlignment.Bottom;
            slot.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(slot, 1);
            top.Children.Add(slot);
        }
        root.Children.Add(top);
        var stageHost = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Left, IsTabStop = false };
        Grid.SetRow(stageHost, 1);
        root.Children.Add(stageHost);
        void Rebuild()
        {
            Workspace now = current();
            bool visible = showStages() && now != Workspace.Home;
            stageHost.Content = visible ? StageBar(now, navigate) : null;
            Show(stageHost, visible);
        }
        root.Loaded += (_, _) => Rebuild();
        Rebuild();
        root.Tag = (Action)Rebuild;
        return root;
    }

    /// <summary>Re-reads a header's stage rail (its page workspace or project mode changed).</summary>
    internal static void RefreshStages(Grid header)
    {
        if (header.Tag is Action rebuild) rebuild();
    }

    /// <summary>The WPF SourceChip: layers icon, the source sentence, an optional action.</summary>
    internal static Border SourceChip(Binder bind, INotifyPropertyChanged source, Func<string> text, string property, UIElement? action)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement icon = Ui.Icon(PackIconLucideKind.Layers, 15, Ui.Brush("TextFillColorSecondaryBrush"));
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        var label = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        bind.On(source, () =>
        {
            string value = text();
            label.Text = string.IsNullOrWhiteSpace(value) ? L.T("来自设计页合成图") : value;
        }, property);
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (action is FrameworkElement element)
        {
            element.Margin = new Thickness(12, 0, 0, 0);
            element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(element, 2);
            grid.Children.Add(element);
        }
        return new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
            BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
            Child = grid,
        };
    }

    /// <summary>The WPF PathField: label, text box and browse button in one row, optional hint.
    /// Label and hint may follow the view model.</summary>
    internal static StackPanel PathField(Binder bind, INotifyPropertyChanged source, string pathProperty,
        Func<string> get, Action<string> set, Func<string> label, Func<string>? hint, string buttonLabel,
        Action browse, params string[] textProperties)
    {
        var panel = new StackPanel();
        TextBlock labelText = FieldLabel(string.Empty);
        panel.Children.Add(labelText);
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBox box = bind.TwoWay(new TextBox(), source, pathProperty, get, set);
        row.Children.Add(box);
        var button = new Button { Content = string.IsNullOrWhiteSpace(buttonLabel) ? L.T("浏览") : buttonLabel };
        button.Click += (_, _) => browse();
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        panel.Children.Add(row);
        TextBlock hintText = Hint(string.Empty);
        hintText.FontSize = 12;
        hintText.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(hintText);
        bind.On(source, () =>
        {
            labelText.Text = label();
            Show(labelText, !string.IsNullOrWhiteSpace(labelText.Text));
            hintText.Text = hint?.Invoke() ?? string.Empty;
            Show(hintText, !string.IsNullOrWhiteSpace(hintText.Text));
        }, textProperties);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, labelText.Text);
        return panel;
    }

    internal static Grid TitleRow(string title, Action close)
    {
        var row = new Grid { Height = 40, Padding = new Thickness(16, 0, 6, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
        var button = new Button
        {
            Content = Ui.Icon(PackIconLucideKind.X, 14, Ui.Brush("TextFillColorSecondaryBrush")),
            Padding = new Thickness(10, 6, 10, 6),
            Background = PageChrome.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.T("关闭"));
        button.Click += (_, _) => close();
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        return row;
    }

    /// <summary>A command button: runs the command when it can, follows its CanExecute.</summary>
    internal static Button CommandButton(object content, System.Windows.Input.ICommand command, object? parameter = null, string? style = null)
    {
        var button = new Button { Content = content };
        if (style is not null) button.Style = Ui.ButtonStyle(style);
        return Follow(button, command, parameter);
    }

    /// <summary>Wires an existing button to a command as WPF Button.Command does: the click
    /// runs it only when it can, and the button is enabled exactly while it can.</summary>
    internal static Button Follow(Button button, System.Windows.Input.ICommand command, object? parameter = null)
    {
        button.Click += (_, _) => { if (command.CanExecute(parameter)) command.Execute(parameter); };
        button.IsEnabled = command.CanExecute(parameter);
        EventHandler changed = (_, _) => button.IsEnabled = command.CanExecute(parameter);
        command.CanExecuteChanged += changed;
        button.Unloaded += (_, _) => command.CanExecuteChanged -= changed;
        button.Loaded += (_, _) =>
        {
            command.CanExecuteChanged -= changed;
            command.CanExecuteChanged += changed;
            button.IsEnabled = command.CanExecute(parameter);
        };
        return button;
    }

    /// <summary>A two-way check box on a bool view-model property.</summary>
    internal static CheckBox Check(Binder bind, string content, INotifyPropertyChanged source, string property, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Content = content };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, content);
        bind.On(source, () => box.IsChecked = get(), property);
        box.Click += (_, _) => set(box.IsChecked == true);
        return box;
    }

    /// <summary>The WPF InterleaveToggle: "启用 CD-DA 延迟交织" with its hint hotspot.</summary>
    internal static StackPanel InterleaveToggle(Binder bind, INotifyPropertyChanged source, string property, Func<bool> get, Action<bool> set,
        string? label = null, string? hint = null, string? automationName = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        CheckBox box = Check(bind, string.IsNullOrWhiteSpace(label) ? L.T("启用 CD-DA 延迟交织") : label, source, property, get, set);
        box.VerticalAlignment = VerticalAlignment.Center;
        if (automationName is not null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, automationName);
        row.Children.Add(box);
        row.Children.Add(HelpHint(string.IsNullOrWhiteSpace(hint)
            ? L.T("如您在盘片制作时勾选了“启用 CD-DA 延迟交织”，则应勾选该选项。")
            : hint));
        return row;
    }

    /// <summary>The WPF DvdReadCompatibilityToggle: the wrapping check box, the mode picker
    /// while it is on (legacy modes listed only when a project already uses one, disabled), and
    /// the hint.</summary>
    internal static StackPanel DvdReadCompatibility(Binder bind, INotifyPropertyChanged source,
        Func<bool> isChecked, Action<bool> setChecked, Func<string> mode, Action<string> setMode,
        Func<bool> isEditable, params string[] properties)
    {
        var panel = new StackPanel();
        var box = new CheckBox { Content = new TextBlock { Text = L.T("DvdReadCompatibility.Label"), TextWrapping = TextWrapping.Wrap } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, L.T("DvdReadCompatibility.Label"));
        box.Click += (_, _) => setChecked(box.IsChecked == true);
        panel.Children.Add(box);

        var picker = new ComboBox { Margin = new Thickness(0, 6, 0, 0), MinWidth = 220 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, L.T("DvdReadCompatibility.Mode"));
        (string Mode, string Key)[] options =
        [
            (DvdReadCompatibilityModes.WriteSafeLight, "DvdReadCompatibility.Light"),
            (DvdReadCompatibilityModes.WriteSafeStrong, "DvdReadCompatibility.Strong"),
            (DvdReadCompatibilityModes.WriteSafeZone, "DvdReadCompatibility.Zone"),
        ];
        (string Mode, string Key)[] legacy =
        [
            (DvdReadCompatibilityModes.LegacyBridge, "DvdReadCompatibility.LegacyBridge"),
            (DvdReadCompatibilityModes.Periodic9B16, "DvdReadCompatibility.LegacyPeriodic"),
        ];
        bool pushing = false;
        picker.SelectionChanged += (_, _) =>
        {
            if (pushing || picker.SelectedItem is not ComboBoxItem { Tag: string chosen } || chosen == mode()) return;
            setMode(chosen);
        };
        panel.Children.Add(picker);

        TextBlock hint = Hint(L.T("DvdReadCompatibility.Hint"));
        hint.FontSize = 12;
        hint.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(hint);

        bind.On(source, () =>
        {
            pushing = true;
            try
            {
                bool on = isChecked();
                bool editable = isEditable();
                string current = mode();
                box.IsChecked = on;
                box.IsEnabled = editable;
                picker.IsEnabled = editable;
                Show(picker, on);
                picker.Items.Clear();
                ComboBoxItem? selected = null;
                foreach ((string value, string key) in options)
                {
                    var item = new ComboBoxItem { Content = L.T(key), Tag = value };
                    picker.Items.Add(item);
                    if (value == current) selected = item;
                }
                foreach ((string value, string key) in legacy)
                {
                    if (value != current) continue;
                    var item = new ComboBoxItem { Content = L.T(key), Tag = value, IsEnabled = false };
                    picker.Items.Add(item);
                    selected = item;
                }
                picker.SelectedItem = selected;
            }
            finally { pushing = false; }
        }, properties);
        return panel;
    }

    /// <summary>The WPF DangerCard: the soft warning surface that holds the burn action.</summary>
    internal static Border DangerCard(UIElement child) => new()
    {
        Padding = new Thickness(20),
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),
        Background = Ui.Brush("SystemFillColorCautionBackgroundBrush"),
        BorderBrush = Ui.Brush("SystemFillColorCautionBrush"),
        Child = child,
    };

    /// <summary>The WPF DangerButton: critical-red fill with its own hover and pressed shades.</summary>
    internal static Button DangerButton(string text)
    {
        var button = new Button { Content = text, Padding = new Thickness(16, 6, 16, 6) };
        Brush red = Ui.Brush("SystemFillColorCriticalBrush");
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        button.Resources["ButtonBackground"] = red;
        button.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C));
        button.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xA4, 0x26, 0x2C));
        button.Resources["ButtonForeground"] = white;
        button.Resources["ButtonForegroundPointerOver"] = white;
        button.Resources["ButtonForegroundPressed"] = white;
        button.Resources["ButtonBorderBrush"] = red;
        button.Resources["ButtonBorderBrushPointerOver"] = red;
        return button;
    }

    /// <summary>Items of a combo box from a view-model list, with two-way selection.</summary>
    internal static void BindCombo<T>(Binder bind, ComboBox combo, INotifyPropertyChanged source, string itemsProperty, string selectedProperty,
        Func<IReadOnlyList<T>?> items, Func<T?> selected, Action<T?> select, Func<T, string> display) where T : class
    {
        bool pushing = false;
        var current = new List<T>();
        void Refill()
        {
            pushing = true;
            try
            {
                current = new List<T>(items() ?? []);
                combo.Items.Clear();
                foreach (T item in current) combo.Items.Add(new ComboBoxItem { Content = display(item) });
                combo.SelectedIndex = selected() is { } chosen ? current.IndexOf(chosen) : -1;
            }
            finally { pushing = false; }
        }
        bind.On(source, Refill, itemsProperty);
        bind.On(source, () =>
        {
            pushing = true;
            try { combo.SelectedIndex = selected() is { } chosen ? current.IndexOf(chosen) : -1; }
            finally { pushing = false; }
        }, selectedProperty);
        combo.SelectionChanged += (_, _) =>
        {
            if (pushing) return;
            T? chosen = combo.SelectedIndex >= 0 && combo.SelectedIndex < current.Count ? current[combo.SelectedIndex] : null;
            if (!ReferenceEquals(chosen, selected())) select(chosen);
        };
    }

    /// <summary>The WPF MonitorCard: header band (icon, title, right-aligned subtitle, action
    /// slot), the body, and a footer status band that hides while the status is empty.</summary>
    internal static Border MonitorCard(out TextBlock title, out TextBlock subtitle, out TextBlock status, out Border statusBand,
        UIElement body, UIElement? actions = null, PackIconLucideKind? icon = null)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new Grid { Margin = new Thickness(14, 0, 10, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (icon is { } kind) left.Children.Add(Ui.Icon(kind, 15, Ui.Brush("TextFillColorSecondaryBrush")));
        title = new TextBlock { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(title);
        head.Children.Add(left);
        subtitle = new TextBlock
        {
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0),
            Foreground = Ui.Brush("TextFillColorSecondaryBrush"),
        };
        Grid.SetColumn(subtitle, 1);
        head.Children.Add(subtitle);
        if (actions is FrameworkElement slot)
        {
            slot.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(slot, 2);
            head.Children.Add(slot);
        }
        grid.Children.Add(Band(head, top: false, new Thickness(0, 10, 0, 10)));
        Grid.SetRow((FrameworkElement)body, 1);
        grid.Children.Add(body);
        status = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        statusBand = Band(status, top: true, new Thickness(12, 6, 12, 6));
        Grid.SetRow(statusBand, 2);
        grid.Children.Add(statusBand);
        Border card = Card(grid, 0);
        return card;
    }

    /// <summary>The WPF card header/footer band: the secondary surface with a divider edge.</summary>
    internal static Border Band(UIElement child, bool top, Thickness padding) => new()
    {
        Padding = padding,
        Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
        BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
        BorderThickness = top ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1),
        Child = child,
    };

    /// <summary>The WPF EmptyStateCard: icon tile, optional title, description, and the one
    /// action that fills the gap (hidden while there is nowhere to go).</summary>
    internal static StackPanel EmptyState(PackIconLucideKind icon, out TextBlock title, out TextBlock description, out Button action)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 380 };
        panel.Children.Add(new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
            BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
            Child = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = Ui.Icon(icon, 28, Ui.Brush("TextFillColorTertiaryBrush")) },
        });
        title = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        panel.Children.Add(title);
        description = Hint(string.Empty);
        description.TextAlignment = TextAlignment.Center;
        description.HorizontalAlignment = HorizontalAlignment.Center;
        description.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(description);
        action = new Button { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(action);
        return panel;
    }

    /// <summary>The WPF GeometrySummary: ruler icon, title and the edit jump, optional details
    /// and note lines below.</summary>
    internal static Border GeometrySummary(string? title, System.Windows.Input.ICommand? edit, out TextBlock details, out TextBlock note, string? editLabel = null)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        FrameworkElement ruler = Ui.Icon(PackIconLucideKind.Ruler, 15, Ui.Brush("TextFillColorSecondaryBrush"));
        ruler.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(ruler);
        TextBlock titleText = FieldLabel(string.IsNullOrWhiteSpace(title) ? L.T("盘片几何") : title, 0);
        titleText.VerticalAlignment = VerticalAlignment.Center;
        titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        left.Children.Add(titleText);
        head.Children.Add(left);
        if (edit is not null)
        {
            Button button = CommandButton(string.IsNullOrWhiteSpace(editLabel) ? L.T("编辑…") : editLabel, edit);
            button.Margin = new Thickness(12, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(button, 1);
            head.Children.Add(button);
        }
        grid.Children.Add(head);
        details = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
        Grid.SetRow(details, 1);
        grid.Children.Add(details);
        note = Hint(string.Empty);
        note.FontSize = 12;
        note.Margin = new Thickness(0, 4, 0, 0);
        note.Visibility = Visibility.Collapsed;
        Grid.SetRow(note, 2);
        grid.Children.Add(note);
        return new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
            BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
            Child = grid,
        };
    }

    /// <summary>A two-way text field with its label above it (the WPF FieldLabel + TextBox pair).</summary>
    internal static StackPanel LabeledBox(Binder bind, string label, INotifyPropertyChanged source, string property, Func<string> get, Action<string> set)
    {
        var panel = new StackPanel();
        panel.Children.Add(FieldLabel(label));
        TextBox box = bind.TwoWay(new TextBox(), source, property, get, set);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, label);
        panel.Children.Add(box);
        return panel;
    }

    /// <summary>A row of equal columns with a gap, for side-by-side fields.</summary>
    internal static Grid Columns(double gap, params UIElement[] cells)
    {
        var grid = new Grid { ColumnSpacing = gap };
        for (int i = 0; i < cells.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn((FrameworkElement)cells[i], i);
            grid.Children.Add(cells[i]);
        }
        return grid;
    }

    /// <summary>The WPF SegmentedControl: two exclusive options, the second one bound.</summary>
    internal static SegmentedControl Segmented(Binder bind, string first, string second, INotifyPropertyChanged source, Func<bool> get, Action<bool> set, params string[] properties)
    {
        var control = new SegmentedControl([first, second], () => get() ? 1 : 0, index => set(index == 1));
        bind.On(source, control.Refresh, properties);
        return control;
    }
}
