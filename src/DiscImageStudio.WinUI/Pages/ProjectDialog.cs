using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>
/// The WPF ProjectDialogWindow (new project / project settings) on ProjectDialogViewModel,
/// shown as a modal card. Left: category tabs over the preset cards; right: the 312 px
/// details pane with name, geometry, errors and the pinned save location; bottom: cancel and
/// confirm. The view model does all validation; this class only binds and wires pickers.
/// </summary>
internal sealed class ProjectDialog : UserControl
{
    private readonly ProjectDialogViewModel _vm;
    private readonly ModalLayer _layer;
    private readonly List<(TextBox Box, string Property, Func<string> Get, Action<string> Set)> _fields = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    // Sized to content (WPF WrapPanel), so a card whose detail wraps is never clipped.
    private readonly Common.WrapPanel _cards = new();
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock _saveHint = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _savedPreset = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12 };
    private readonly TextBlock _bluRayHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 14) };
    private readonly Dictionary<ProjectTemplateTile, Border> _cardBorders = new();

    private ProjectDialog(ProjectDialogViewModel vm, ModalLayer layer, StudioDialogsAccess dialogs)
    {
        _vm = vm;
        _layer = layer;
        vm.PickSaveDirectory = dialogs.PickDirectory;
        vm.CloseWithConfirm = () =>
        {
            _confirmed = true;
            _layer.Close();
        };
        vm.ConfirmPresetSwitch = tile => dialogs.Confirm(
            L.T("切换预设"),
            L.F($"切换为“{tile.Title}”会用该预设的几何参数覆盖当前参数，确认后无法撤销。是否继续？"),
            L.T("覆盖参数"));

        var root = new Grid { Padding = new Thickness(24, 16, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        TextBlock title = Ui.Label(vm.DialogTitle, "SubtitleTextBlockStyle");
        title.Margin = new Thickness(0, 0, 0, 12);
        root.Children.Add(title);

        var body = new Grid();
        Grid.SetRow(body, 1);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 380 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(312) });
        body.Children.Add(BuildPresets());
        UIElement details = BuildDetails();
        Grid.SetColumn((FrameworkElement)details, 2);
        body.Children.Add(details);
        root.Children.Add(body);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        Grid.SetRow(actions, 2);
        var cancel = new Button { Content = L.T("Xaml.Cancel"), MinWidth = 120 };
        cancel.Click += (_, _) => _layer.Close();
        var confirm = new Button { Content = vm.ConfirmLabel, MinWidth = 120, Style = Ui.ButtonStyle("AccentButtonStyle") };
        // Enabled only while the name is non-blank (WPF Command=ConfirmCommand).
        Common.PageChrome.Follow(confirm, vm.ConfirmCommand);
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        root.Children.Add(actions);
        Content = root;
        IsTabStop = true;

        vm.PropertyChanged += OnViewModelChanged;
        Refresh();
    }

    private bool _confirmed;

    /// <summary>Opens the dialog and returns the view model's result once it has closed,
    /// or null when it was cancelled (the WPF DialogResult contract).</summary>
    internal static async Task<ProjectDialogResult?> ShowAsync(ProjectDialogViewModel vm, ModalLayer layer, StudioDialogsAccess dialogs)
    {
        var dialog = new ProjectDialog(vm, layer, dialogs);
        try
        {
            await layer.ShowAsync(dialog, 992, 640);
        }
        finally
        {
            vm.PropertyChanged -= dialog.OnViewModelChanged;
        }
        return dialog._confirmed ? vm.Result : null;
    }

    private FrameworkElement BuildPresets()
    {
        var column = new Grid();
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        if (_vm.EditMode)
        {
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            head.Children.Add(Ui.Label(L.T("Xaml.ChangePreset"), "BodyStrongTextBlockStyle"));
            TextBlock hint = Ui.Label(L.T("Xaml.SelectingAnotherPresetReplacesTheCurrentGeometryParametersAfter"), "CaptionTextBlockStyle", Ui.Brush("TextFillColorSecondaryBrush"));
            hint.Margin = new Thickness(0, 4, 0, 0);
            head.Children.Add(hint);
            column.Children.Add(head);
        }
        else
        {
            // Text tabs with a 2 px accent baseline under the open category.
            for (int i = 0; i < _vm.TemplateCategories.Count; i++)
            {
                int index = i;
                var tab = new Button
                {
                    Content = _vm.TemplateCategories[i],
                    Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(0, 0, 4, 6),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0, 0, 0, 2),
                    CornerRadius = new CornerRadius(0),
                };
                tab.Click += (_, _) => _vm.TemplateCategoryIndex = index;
                _tabs.Children.Add(tab);
            }
            // One tab stop for the tab row, arrows between tabs (WPF TabNavigation=Once).
            _tabs.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Once;
            _tabs.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;
            column.Children.Add(_tabs);
        }
        var cards = new Grid();
        Grid.SetRow(cards, 1);
        _cards.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;
        _cards.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Once;
        cards.Children.Add(new ScrollViewer { Content = _cards, Padding = new Thickness(0, 4, 0, 0) });
        cards.Children.Add(_empty);
        column.Children.Add(cards);
        return column;
    }

    private UIElement BuildDetails()
    {
        var pane = new Border
        {
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(18),
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var stack = new StackPanel();
        TextBlock heading = Ui.Label(L.T("Xaml.PresetDetails"), "BodyStrongTextBlockStyle");
        heading.Margin = new Thickness(0, 0, 0, 14);
        stack.Children.Add(heading);
        stack.Children.Add(Field(L.T("Xaml.ProjectName"), nameof(ProjectDialogViewModel.Name), () => _vm.Name, v => _vm.Name = v, double.NaN, maxLength: 80));

        var geometry = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 136, Margin = new Thickness(0, 16, 0, 0) };
        geometry.Children.Add(Field(L.T("Xaml.InnerR0Mm"), nameof(ProjectDialogViewModel.InnerRadiusText), () => _vm.InnerRadiusText, v => _vm.InnerRadiusText = v, 124));
        geometry.Children.Add(Field(L.T("Xaml.OuterR1Mm"), nameof(ProjectDialogViewModel.OuterRadiusText), () => _vm.OuterRadiusText, v => _vm.OuterRadiusText = v, 124));
        geometry.Children.Add(Field(L.T("Xaml.GeometryTotalSectors"), nameof(ProjectDialogViewModel.SectorsText), () => _vm.SectorsText, v => _vm.SectorsText = v, 124));
        FrameworkElement usable = Field(L.T("Xaml.UsableSectors"), nameof(ProjectDialogViewModel.UsableSectorsText), () => _vm.UsableSectorsText, v => _vm.UsableSectorsText = v, 124);
        ToolTipService.SetToolTip(usable, L.T("Xaml.UsableSectorsHint"));
        geometry.Children.Add(usable);
        geometry.Children.Add(Field(L.T("Xaml.LinearTerm"), nameof(ProjectDialogViewModel.PitchLinearText), () => _vm.PitchLinearText, v => _vm.PitchLinearText = v, 124));
        geometry.Children.Add(Field(L.T("Xaml.QuadraticTerm"), nameof(ProjectDialogViewModel.PitchQuadraticText), () => _vm.PitchQuadraticText, v => _vm.PitchQuadraticText = v, 124));
        geometry.Children.Add(Field(L.T("Xaml.CubicTerm"), nameof(ProjectDialogViewModel.PitchCubicText), () => _vm.PitchCubicText, v => _vm.PitchCubicText = v, 124));
        stack.Children.Add(geometry);
        _bluRayHint.Text = L.T("Xaml.SingleLayerBDRSectorsMustBeAMultiple");
        _bluRayHint.Foreground = Ui.Brush("TextFillColorSecondaryBrush");
        stack.Children.Add(_bluRayHint);

        if (_vm.EditMode)
        {
            var family = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            family.Children.Add(new TextBlock { Text = L.T("Xaml.DiscType"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            family.Children.Add(new Border { Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(2), Background = Ui.Brush("ControlFillColorTertiaryBrush"), Child = new TextBlock { Text = _vm.FamilyBadge, FontSize = 11 } });
            stack.Children.Add(family);
            var save = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            var saveButton = new Button { Content = L.T("Xaml.SaveParametersAsPreset") };
            saveButton.Click += (_, _) => _vm.SaveAsPresetCommand.Execute(null);
            save.Children.Add(saveButton);
            _savedPreset.Foreground = Ui.Brush("SystemFillColorSuccessBrush");
            save.Children.Add(_savedPreset);
            stack.Children.Add(save);
        }
        _error.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        stack.Children.Add(_error);
        grid.Children.Add(new ScrollViewer { Content = stack });

        // The save location is pinned under the scrolling fields: it names the file to create.
        var location = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        Grid.SetRow(location, 1);
        location.Children.Add(new TextBlock { Text = L.T("Xaml.SaveLocation"), Margin = new Thickness(0, 0, 0, 6) });
        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(Box(nameof(ProjectDialogViewModel.SaveDirectory), () => _vm.SaveDirectory, v => _vm.SaveDirectory = v));
        var browse = new Button { Content = L.T("Xaml.Browse") };
        browse.Click += (_, _) => _vm.BrowseSavePathCommand.Execute(null);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        location.Children.Add(pathRow);
        _saveHint.Foreground = Ui.Brush("TextFillColorSecondaryBrush");
        location.Children.Add(_saveHint);
        grid.Children.Add(location);
        pane.Child = grid;
        return pane;
    }

    private FrameworkElement Field(string label, string property, Func<string> get, Action<string> set, double width, int maxLength = 0)
    {
        var field = new StackPanel { Width = width, Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Left };
        if (double.IsNaN(width)) field.HorizontalAlignment = HorizontalAlignment.Stretch;
        field.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });
        TextBox box = Box(property, get, set);
        if (maxLength > 0) box.MaxLength = maxLength;
        field.Children.Add(box);
        return field;
    }

    /// <summary>A two-way text binding: every keystroke goes to the view model (WPF
    /// UpdateSourceTrigger=PropertyChanged); view-model changes come back without moving the
    /// caret when the text is already the same.</summary>
    private TextBox Box(string property, Func<string> get, Action<string> set)
    {
        var box = new TextBox { Text = get() ?? string.Empty };
        box.TextChanged += (_, _) => { if (box.Text != (get() ?? string.Empty)) set(box.Text); };
        _fields.Add((box, property, get, set));
        return box;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach ((TextBox box, string property, Func<string> get, _) in _fields)
        {
            if (e.PropertyName == property || string.IsNullOrEmpty(e.PropertyName))
            {
                string value = get() ?? string.Empty;
                if (box.Text != value) box.Text = value;
            }
        }
        if (e.PropertyName is nameof(ProjectDialogViewModel.VisibleTemplates) or nameof(ProjectDialogViewModel.TemplateCategoryIndex) or nameof(ProjectDialogViewModel.AllTemplates))
            BuildCards();
        Refresh();
    }

    private void BuildCards()
    {
        _cards.Children.Clear();
        _cardBorders.Clear();
        foreach (ProjectTemplateTile tile in _vm.VisibleTemplates)
        {
            var stack = new StackPanel();
            var top = new Grid { Height = 30, Margin = new Thickness(0, 0, 0, 10) };
            PackIconLucideKind kind = Enum.TryParse(tile.IconKind, out PackIconLucideKind parsed) ? parsed : PackIconLucideKind.Disc;
            FrameworkElement icon = Ui.Icon(kind, 28, Ui.Brush("TextFillColorSecondaryBrush"));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            top.Children.Add(icon);
            if (tile.HasContributor)
            {
                FrameworkElement sprout = Ui.Icon(PackIconLucideKind.Sprout, 13, Ui.Brush("AccentTextFillColorPrimaryBrush"));
                sprout.HorizontalAlignment = HorizontalAlignment.Left;
                sprout.VerticalAlignment = VerticalAlignment.Top;
                sprout.Margin = new Thickness(0, -3, 0, 0);
                sprout.IsHitTestVisible = true;
                ToolTipService.SetToolTip(sprout, new ToolTip { Content = tile.ContributorToolTip, Placement = Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom });
                top.Children.Add(sprout);
            }
            if (tile.IsUserPreset)
            {
                top.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Padding = new Thickness(4, 1, 4, 1),
                    CornerRadius = new CornerRadius(2),
                    Background = Ui.Brush("ControlFillColorTertiaryBrush"),
                    Child = new TextBlock { Text = L.T("Xaml.Custom"), FontSize = 10 },
                });
            }
            stack.Children.Add(top);
            stack.Children.Add(new TextBlock { Text = tile.Title, FontWeight = Microsoft.UI.Text.FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 2) });
            stack.Children.Add(new TextBlock { Text = tile.Detail, FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
            var card = new Border
            {
                Width = 148,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(10, 14, 10, 14),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Child = stack,
            };
            // Keyboard reach (WPF ListBox): each card is a focus stop; arrows move between
            // cards and the focused card becomes the selection; hand cursor on hover.
            var host = new Common.PageChrome.HandContent
            {
                Content = card,
                IsTabStop = true,
                UseSystemFocusVisuals = true,
                Margin = card.Margin,
                CornerRadius = card.CornerRadius,
            };
            card.Margin = new Thickness(0);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(host, tile.Title);
            ToolTipService.SetToolTip(host, tile.Title);
            host.Tapped += (_, _) => _vm.SelectedTemplate = tile;
            host.GotFocus += (_, _) => { if (host.FocusState == FocusState.Keyboard) _vm.SelectedTemplate = tile; };
            host.PointerEntered += (_, _) => Paint(card, tile, hovered: true);
            host.PointerExited += (_, _) => Paint(card, tile, hovered: false);
            if (tile.IsUserPreset)
            {
                var menu = new MenuFlyout();
                var delete = new MenuFlyoutItem { Text = L.T("Xaml.DeletePreset") };
                delete.Click += (_, _) => _vm.DeletePresetCommand.Execute(tile);
                menu.Items.Add(delete);
                host.ContextFlyout = menu;
            }
            _cardBorders[tile] = card;
            Paint(card, tile, hovered: false);
            _cards.Children.Add(host);
        }
    }

    /// <summary>Brand outline for the selected card, a stronger divider on hover (WPF triggers).</summary>
    private void Paint(Border card, ProjectTemplateTile tile, bool hovered)
    {
        bool selected = Equals(_vm.SelectedTemplate, tile);
        card.Background = Ui.Brush(selected ? "ControlFillColorSecondaryBrush" : "CardBackgroundFillColorDefaultBrush");
        card.BorderBrush = Ui.Brush(selected ? "AccentFillColorDefaultBrush" : hovered ? "ControlStrongStrokeColorDefaultBrush" : "CardStrokeColorDefaultBrush");
    }

    private void Refresh()
    {
        if (_cards.Children.Count == 0 && _vm.VisibleTemplates.Count > 0) BuildCards();
        foreach ((ProjectTemplateTile tile, Border card) in _cardBorders) Paint(card, tile, hovered: false);
        for (int i = 0; i < _tabs.Children.Count; i++)
        {
            var tab = (Button)_tabs.Children[i];
            bool open = i == _vm.TemplateCategoryIndex;
            tab.BorderBrush = open ? Ui.Brush("AccentFillColorDefaultBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            tab.Foreground = Ui.Brush(open ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        }
        _empty.Text = _vm.EmptyCategoryHint;
        _empty.Visibility = _vm.HasVisibleTemplates ? Visibility.Collapsed : Visibility.Visible;
        _error.Text = _vm.ErrorMessage;
        _saveHint.Text = _vm.SaveFileNameHint;
        _savedPreset.Text = _vm.SavedPresetMessage;
        _bluRayHint.Visibility = _vm.IsBluRay ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>What the project dialog needs from the window: a folder picker owned by the main
/// window and the in-window confirmation.</summary>
internal sealed record StudioDialogsAccess(Func<string, string?> PickDirectory, Func<string, string, string, Task<bool>> Confirm);
