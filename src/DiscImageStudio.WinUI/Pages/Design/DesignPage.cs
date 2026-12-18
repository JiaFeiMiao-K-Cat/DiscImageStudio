using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;

namespace DiscImageStudio.WinUI.Pages.Design;

/// <summary>WinUI port of the WPF DesignView on the same DesignViewModel: the layer stack and
/// disc files on the left, the millimetre canvas in the middle, the selected layer's
/// properties on the right. Below <see cref="NarrowBreakpoint"/> the panels stack under the
/// canvas and the page scrolls as one surface. Arrow keys nudge, Delete removes, Escape clears
/// the selection; image files can be dropped anywhere on the page.</summary>
internal sealed class DesignPage : UserControl
{
    private const double NarrowBreakpoint = 900;
    private const double StackedCanvasHeight = 380;
    private const double StackedLayersHeight = 260;
    private const double SidePanelWidth = 224;
    private static readonly TimeSpan RowShiftDuration = TimeSpan.FromMilliseconds(160);

    private readonly DesignViewModel _vm;
    private readonly Binder _bind = new();
    private readonly Binder _propsBind = new();
    private readonly ScrollViewer _workScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid _workspace = new();
    private readonly ScrollViewer _leftScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ScrollViewer _rightScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid _leftRail = new();
    private readonly StackPanel _rightRail = new();
    private readonly Border _layersCard;
    private readonly Border _filesCard;
    private readonly Border _canvasCard;
    private readonly StackPanel _layerRows = new();
    private readonly ScrollViewer _layerScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Microsoft.UI.Xaml.Controls.Canvas _dragOverlay = new() { IsHitTestVisible = false };
    private readonly TextBlock _layerCount = Hint(string.Empty);
    private readonly Dictionary<DesignLayerViewModel, LayerRow> _rows = new();
    private readonly StackPanel _props = new();
    private bool? _narrow;

    private DesignLayerViewModel? _pressLayer;
    private Point _pressPoint;
    private LayerDrag? _drag;

    internal DesignPage(DesignViewModel vm)
    {
        _vm = vm;
        Surface = new DesignCanvas(vm);
        IsTabStop = false;
        AllowDrop = true;

        var root = new Grid { Padding = new Thickness(32, 20, 32, 32) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(BuildHeader());

        _layersCard = BuildLayersCard();
        _filesCard = BuildFilesCard();
        _canvasCard = BuildCanvasCard();
        Border propsCard = Card(_props, new Thickness(14));
        BuildProperties();

        _leftRail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 260 });
        _leftRail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _leftRail.Children.Add(_layersCard);
        var lowerLeft = new StackPanel();
        lowerLeft.Children.Add(_filesCard);
        _lowerLeft = lowerLeft;
        Grid.SetRow(lowerLeft, 1);
        _leftRail.Children.Add(lowerLeft);
        _leftScroll.Content = _leftRail;
        _rightRail.Children.Add(propsCard);
        Tone = DesignSideCards.Tone(vm, _bind);
        Border toneCard = Card(Tone, new Thickness(14));
        toneCard.Margin = new Thickness(0, 16, 0, 0);
        _rightRail.Children.Add(toneCard);
        _rightScroll.Content = _rightRail;

        foreach (double width in new[] { SidePanelWidth, 16, -1, 16, SidePanelWidth })
            _workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        _workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workspace.Children.Add(_leftScroll);
        _workspace.Children.Add(_canvasCard);
        _workspace.Children.Add(_rightScroll);
        _workScroll.Content = _workspace;
        Grid.SetRow(_workScroll, 1);
        root.Children.Add(_workScroll);
        Content = root;

        SizeChanged += (_, _) => UpdateResponsiveLayout();
        _workScroll.SizeChanged += (_, _) => UpdateResponsiveLayout();
        _lowerLeft.SizeChanged += (_, _) => UpdateResponsiveLayout();
        PreviewKeyDown += OnPageKeyDown;
        DragEnter += OnDragEnter;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    internal DesignCanvas Surface { get; }

    internal TonePanel Tone { get; }

    private readonly StackPanel _lowerLeft;

    internal int LayerRowCount => _rows.Count;

    internal bool ShowsProperties => _vm.SelectedLayer is not null && _props.Children.Count > 2;

    private void Attach()
    {
        _vm.Layers.CollectionChanged += OnLayersChanged;
        _vm.PropertyChanged += OnViewModelChanged;
        RebuildRows();
        BuildProperties();
        UpdateResponsiveLayout();
    }

    private void Detach()
    {
        FinishDrag(commit: false);
        _vm.Layers.CollectionChanged -= OnLayersChanged;
        _vm.PropertyChanged -= OnViewModelChanged;
        _propsBind.Dispose();
        foreach (LayerRow row in _rows.Values) row.Bind.Dispose();
        _rows.Clear();
        _layerRows.Children.Clear();
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DesignViewModel.SelectedLayer))
        {
            UpdateRowSelection();
            BuildProperties();
        }
    }

    // ---- Building blocks ----

    private static Border Card(UIElement child, Thickness padding) => new()
    {
        Padding = padding,
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),
        Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
        Child = child,
    };

    private static TextBlock PanelTitle(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14 };

    private static TextBlock Hint(string text) => Ui.Label(text, "CaptionTextBlockStyle", Ui.Brush("TextFillColorSecondaryBrush"));

    private static TextBlock FieldLabel(string text) => new() { Text = text, FontSize = 12, Margin = new Thickness(0, 0, 0, 4), Foreground = Ui.Brush("TextFillColorSecondaryBrush") };

    private static Button IconButton(PackIconLucideKind kind, string tip, Action click, double size = 14)
    {
        var button = new Button
        {
            Content = Ui.Icon(kind, size, Ui.Brush("TextFillColorSecondaryBrush")),
            Padding = new Thickness(6),
            MinWidth = 0,
            MinHeight = 0,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private UIElement BuildHeader()
    {
        Button next = Common.PageChrome.CommandButton(L.T("Xaml.NextPreview"), _vm.NavigateCommand, Workspace.Preview);
        return Common.PageChrome.PageHeader(_bind, L.T("Xaml.Design"), null, _vm.NavigateCommand,
            () => Workspace.Design, () => true, next, _vm, () => _vm.FamilyLabel, nameof(DesignViewModel.FamilyLabel));
    }

    // ---- Layers card and drag reorder ----

    private Border BuildLayersCard()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new Grid { Padding = new Thickness(16, 10, 12, 10), Background = Ui.Brush("SubtleFillColorSecondaryBrush") };
        head.Children.Add(PanelTitle(L.T("Xaml.Layers")));
        _layerCount.HorizontalAlignment = HorizontalAlignment.Right;
        _layerCount.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_layerCount);
        grid.Children.Add(head);

        _layerScroll.Content = _layerRows;
        _layerRows.PointerPressed += OnRowsPointerPressed;
        _layerRows.PointerMoved += OnRowsPointerMoved;
        _layerRows.PointerReleased += OnRowsPointerReleased;
        _layerRows.PointerCaptureLost += (_, _) => { _pressLayer = null; FinishDrag(commit: false); };
        _layerRows.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Grid.SetRow(_layerScroll, 1);
        grid.Children.Add(_layerScroll);
        Grid.SetRow(_dragOverlay, 1);
        _dragOverlay.Clip = null;
        grid.Children.Add(_dragOverlay);

        var import = new Button { Content = L.T("Xaml.ImportImages"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(12, 10, 12, 12) };
        import.Click += (_, _) => { if (_vm.ImportImagesCommand.CanExecute(null)) _ = _vm.ImportImagesCommand.ExecuteAsync(null); };
        import.IsEnabled = _vm.ImportImagesCommand.CanExecute(null);
        _vm.ImportImagesCommand.CanExecuteChanged += (_, _) => import.IsEnabled = _vm.ImportImagesCommand.CanExecute(null);
        Grid.SetRow(import, 2);
        grid.Children.Add(import);
        return Card(grid, new Thickness(0));
    }

    private sealed class LayerRow
    {
        internal required DesignLayerViewModel Layer { get; init; }
        internal required Grid Root { get; init; }
        internal required TranslateTransform Shift { get; init; }
        internal required FrameClock ShiftClock { get; init; }
        internal Binder Bind { get; } = new();
    }

    private void OnLayersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        FinishDrag(commit: false);
        RebuildRows();
    }

    private void RebuildRows()
    {
        foreach (LayerRow old in _rows.Values) old.Bind.Dispose();
        _rows.Clear();
        _layerRows.Children.Clear();
        foreach (DesignLayerViewModel layer in _vm.Layers)
        {
            LayerRow row = BuildRow(layer, ghost: false);
            _rows[layer] = row;
            _layerRows.Children.Add(row.Root);
        }
        UpdateRowSelection();
        _layerCount.Text = string.Format(CultureInfo.CurrentCulture, L.T("Xaml.LayerCountFormat"), _vm.Layers.Count);
    }

    private LayerRow BuildRow(DesignLayerViewModel layer, bool ghost)
    {
        var root = new Grid { Padding = new Thickness(10, 6, 10, 6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var shift = new TranslateTransform();
        root.RenderTransform = shift;
        var row = new LayerRow { Layer = layer, Root = root, Shift = shift, ShiftClock = new FrameClock(0, value => shift.Y = value) };

        var thumbnail = new Image { Width = 36, Height = 36, Stretch = Stretch.Uniform };
        thumbnail.Source = WpfImageBridge.ToWinUI(layer.Thumbnail ?? layer.Image);
        root.Children.Add(new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(2),
            Background = Ui.Brush("SubtleFillColorSecondaryBrush"),
            Child = thumbnail,
        });

        var text = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock coords = Hint(string.Empty);
        coords.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(name);
        text.Children.Add(coords);
        Grid.SetColumn(text, 1);
        root.Children.Add(text);

        var eye = new Button
        {
            Padding = new Thickness(6),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(eye, L.T("Xaml.ShowHide"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(eye, L.T("Xaml.ShowOrHideLayer"));
        eye.Click += (_, _) => _vm.ToggleVisibilityCommand.Execute(layer);
        Grid.SetColumn(eye, 2);
        root.Children.Add(eye);

        row.Bind.On(layer, () =>
        {
            name.Text = layer.Name;
            coords.Text = string.Format(CultureInfo.CurrentCulture, "{0:F2}, {1:F2} mm", layer.TranslateXMm, layer.TranslateYMm);
            eye.Content = layer.IsVisible
                ? Ui.Icon(PackIconLucideKind.Eye, 15, Ui.Brush("TextFillColorPrimaryBrush"))
                : Ui.Icon(PackIconLucideKind.EyeOff, 15, Ui.Brush("TextFillColorTertiaryBrush"));
        }, nameof(DesignLayerViewModel.Name), nameof(DesignLayerViewModel.TranslateXMm),
            nameof(DesignLayerViewModel.TranslateYMm), nameof(DesignLayerViewModel.IsVisible));

        if (!ghost)
        {
            var menu = new MenuFlyout();
            var delete = new MenuFlyoutItem { Text = L.T("Xaml.DeleteLayer") };
            delete.Click += (_, _) => { if (_vm.RemoveSelectedCommand.CanExecute(null)) _vm.RemoveSelectedCommand.Execute(null); };
            menu.Items.Add(delete);
            menu.Opening += (_, _) => delete.IsEnabled = _vm.RemoveSelectedCommand.CanExecute(null);
            root.ContextFlyout = menu;
            // The menu acts on the selection, so the row it opens on is selected first.
            root.ContextRequested += (_, _) => _vm.SelectedLayer = layer;
        }
        return row;
    }

    private void UpdateRowSelection()
    {
        foreach (LayerRow row in _rows.Values)
            row.Root.Background = row.Layer == _vm.SelectedLayer
                ? Ui.Brush("SubtleFillColorSecondaryBrush")
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private LayerRow? RowAt(object? source)
    {
        for (var element = source as DependencyObject; element is not null && element != _layerRows; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase) return null;
            if (element is Grid grid && _rows.Values.FirstOrDefault(row => row.Root == grid) is { } row) return row;
        }
        return null;
    }

    private void OnRowsPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _pressLayer = null;
        PointerPoint point = e.GetCurrentPoint(_layerRows);
        if (_drag is not null || !point.Properties.IsLeftButtonPressed || RowAt(e.OriginalSource) is not { } row) return;
        _pressLayer = row.Layer;
        _pressPoint = point.Position;
        _vm.SelectedLayer = row.Layer;
        _layerRows.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnRowsPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Point current = e.GetCurrentPoint(_layerRows).Position;
        if (_drag is not null)
        {
            UpdateDrag(current);
            e.Handled = true;
            return;
        }
        if (_pressLayer is null) return;
        if (Math.Abs(current.X - _pressPoint.X) < 4 && Math.Abs(current.Y - _pressPoint.Y) < 4) return;
        BeginDrag(_pressLayer, current);
        e.Handled = true;
    }

    private void OnRowsPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not null)
        {
            FinishDrag(commit: true);
            e.Handled = true;
        }
        _pressLayer = null;
        _layerRows.ReleasePointerCapture(e.Pointer);
    }

    private sealed class LayerDrag
    {
        internal required LayerRow Row { get; init; }
        internal required FrameworkElement Ghost { get; init; }
        internal required LayerRow[] Rows { get; init; }
        internal required int From { get; init; }
        internal required double RowHeight { get; init; }
        internal required Point Grab { get; init; }
        internal required Point OverlayOffset { get; init; }
        internal int Slot { get; set; } = -1;
    }

    /// <summary>As in WPF: a copy of the pressed row rides under the pointer on the card's own
    /// overlay, the row itself turns transparent, and the neighbouring rows slide one row height
    /// into the gap as the pointer crosses each midpoint.</summary>
    private void BeginDrag(DesignLayerViewModel layer, Point pointer)
    {
        if (!_rows.TryGetValue(layer, out LayerRow? row) || row.Root.ActualHeight <= 0) return;
        LayerRow[] rows = _vm.Layers.Select(item => _rows[item]).ToArray();
        int from = Array.IndexOf(rows, row);
        if (from < 0) return;
        Point origin = row.Root.TransformToVisual(_layerRows).TransformPoint(default);
        Point overlay = _layerRows.TransformToVisual(_dragOverlay).TransformPoint(default);

        LayerRow ghostRow = BuildRow(layer, ghost: true);
        ghostRow.Root.Width = row.Root.ActualWidth;
        ghostRow.Root.Height = row.Root.ActualHeight;
        ghostRow.Root.Background = Ui.Brush("SolidBackgroundFillColorTertiaryBrush");
        ghostRow.Root.RenderTransform = null;
        var ghost = new Border
        {
            Child = ghostRow.Root,
            BorderThickness = new Thickness(1),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 24),
            IsHitTestVisible = false,
        };
        _dragOverlay.Children.Clear();
        _dragOverlay.Children.Add(ghost);
        row.Root.Opacity = 0;
        _drag = new LayerDrag
        {
            Row = row,
            Ghost = ghost,
            Rows = rows,
            From = from,
            RowHeight = row.Root.ActualHeight,
            Grab = new Point(pointer.X - origin.X, pointer.Y - origin.Y),
            OverlayOffset = overlay,
        };
        UpdateDrag(pointer);
    }

    private void UpdateDrag(Point pointer)
    {
        if (_drag is not { } drag) return;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(drag.Ghost, pointer.X + drag.OverlayOffset.X - drag.Grab.X);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(drag.Ghost, pointer.Y + drag.OverlayOffset.Y - drag.Grab.Y);
        AutoScroll(pointer);
        int slot = SlotAt(drag, pointer.Y);
        if (slot == drag.Slot) return;
        drag.Slot = slot;
        for (int index = 0; index < drag.Rows.Length; index++)
        {
            if (index == drag.From) continue;
            double target = 0;
            if (slot > drag.From && index > drag.From && index < slot) target = -drag.RowHeight;
            else if (slot < drag.From && index >= slot && index < drag.From) target = drag.RowHeight;
            LayerRow row = drag.Rows[index];
            if (Math.Abs(row.ShiftClock.Value - target) >= 0.5 || row.ShiftClock.IsRunning)
                row.ShiftClock.Run(target, RowShiftDuration, StudioTiming.EaseOut);
        }
    }

    /// <summary>The slot under the pointer from the rows' resting positions (live position minus
    /// this drag's shift), so it cannot drift while a shift is mid-flight or the list scrolls.</summary>
    private int SlotAt(LayerDrag drag, double pointerY)
    {
        int slot = 0;
        for (int index = 0; index < drag.Rows.Length; index++)
        {
            LayerRow row = drag.Rows[index];
            double top = row.Root.TransformToVisual(_layerRows).TransformPoint(default).Y - row.Shift.Y;
            if (pointerY <= top + row.Root.ActualHeight / 2) return slot;
            slot = index + 1;
        }
        return slot;
    }

    private void AutoScroll(Point pointer)
    {
        Point inViewport = _layerRows.TransformToVisual(_layerScroll).TransformPoint(pointer);
        const double edge = 24, step = 18;
        if (inViewport.Y < edge) _layerScroll.ChangeView(null, _layerScroll.VerticalOffset - step, null, true);
        else if (inViewport.Y > _layerScroll.ViewportHeight - edge) _layerScroll.ChangeView(null, _layerScroll.VerticalOffset + step, null, true);
    }

    /// <summary>On commit the shifts are cleared outright (the model move lands the rows where
    /// the animation was heading); a cancelled drag eases them back and fades the ghost out.</summary>
    private void FinishDrag(bool commit)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        drag.Row.Root.Opacity = 1;
        foreach (LayerRow row in drag.Rows)
        {
            if (commit || Math.Abs(row.ShiftClock.Value) <= 0.5) row.ShiftClock.Snap(0);
            else row.ShiftClock.Run(0, RowShiftDuration, StudioTiming.EaseOut);
        }
        if (commit)
        {
            _dragOverlay.Children.Remove(drag.Ghost);
            if (drag.Slot >= 0) _vm.MoveLayer(drag.Row.Layer, drag.Slot);
        }
        else
        {
            var fade = new FrameClock(1, value => drag.Ghost.Opacity = value);
            fade.Run(0, RowShiftDuration, StudioTiming.EaseOut, () => _dragOverlay.Children.Remove(drag.Ghost));
        }
    }

    // ---- Disc files card ----

    private Border BuildFilesCard()
    {
        var stack = new StackPanel();
        TextBlock title = PanelTitle(L.T("Xaml.DiscFiles"));
        title.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(title);

        var overflow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 12) };
        FrameworkElement alert = Ui.Icon(PackIconLucideKind.TriangleAlert, 14, Ui.Brush("SystemFillColorCriticalBrush"));
        alert.VerticalAlignment = VerticalAlignment.Center;
        var overflowText = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 170, Foreground = Ui.Brush("SystemFillColorCriticalBrush") };
        overflow.Children.Add(alert);
        overflow.Children.Add(overflowText);
        _bind.On(_vm, () =>
        {
            overflow.Visibility = _vm.DataRegionOverflow ? Visibility.Visible : Visibility.Collapsed;
            overflowText.Text = _vm.DataRegionOverflowText;
        }, nameof(DesignViewModel.DataRegionOverflow), nameof(DesignViewModel.DataRegionOverflowText));
        stack.Children.Add(overflow);

        DiscParametersState state = _vm.State;
        stack.Children.Add(FamilyFiles(() => _vm.IsCd, L.T("Xaml.Folder"),
            nameof(DiscParametersState.CdDataDirectory), () => state.CdDataDirectory, v => state.CdDataDirectory = v,
            nameof(DiscParametersState.HasCdFiles), () => state.HasCdFiles,
            nameof(DiscParametersState.CdFilesAtOuterRing), () => state.CdFilesAtOuterRing, v => state.CdFilesAtOuterRing = v,
            nameof(DiscParametersState.CdOuterRingBleed), () => state.CdOuterRingBleed, v => state.CdOuterRingBleed = v,
            L.T("Xaml.UsesAnAudioTrackWithoutFilesSwitchesToA")));
        stack.Children.Add(FamilyFiles(() => _vm.IsDvd, L.T("Xaml.FolderOptional"),
            nameof(DiscParametersState.DvdDataDirectory), () => state.DvdDataDirectory, v => state.DvdDataDirectory = v,
            nameof(DiscParametersState.HasDvdFiles), () => state.HasDvdFiles,
            nameof(DiscParametersState.DvdFilesAtOuterRing), () => state.DvdFilesAtOuterRing, v => state.DvdFilesAtOuterRing = v,
            nameof(DiscParametersState.DvdOuterRingBleed), () => state.DvdOuterRingBleed, v => state.DvdOuterRingBleed = v, null));
        stack.Children.Add(FamilyFiles(() => _vm.IsBluRay, L.T("Xaml.FolderOptional"),
            nameof(DiscParametersState.BdDataDirectory), () => state.BdDataDirectory, v => state.BdDataDirectory = v,
            nameof(DiscParametersState.HasBluRayFiles), () => state.HasBluRayFiles,
            nameof(DiscParametersState.BdFilesAtOuterRing), () => state.BdFilesAtOuterRing, v => state.BdFilesAtOuterRing = v,
            nameof(DiscParametersState.BdOuterRingBleed), () => state.BdOuterRingBleed, v => state.BdOuterRingBleed = v, null));
        Border card = Card(stack, new Thickness(14));
        card.Margin = new Thickness(0, 16, 0, 0);
        return card;
    }

    /// <summary>One family's folder field, ring placement and bleed option, shown only while the
    /// project is that family (the WPF VisibilityGate pairs).</summary>
    private StackPanel FamilyFiles(Func<bool> isFamily, string folderLabel,
        string directoryName, Func<string> directory, Action<string> setDirectory,
        string hasFilesName, Func<bool> hasFiles,
        string outerName, Func<bool> outer, Action<bool> setOuter,
        string bleedName, Func<bool> bleed, Action<bool> setBleed, string? footer)
    {
        DiscParametersState state = _vm.State;
        var panel = new StackPanel();
        _bind.On(_vm, () => panel.Visibility = isFamily() ? Visibility.Visible : Visibility.Collapsed,
            nameof(DesignViewModel.IsCd), nameof(DesignViewModel.IsDvd), nameof(DesignViewModel.IsBluRay), nameof(DesignViewModel.FamilyLabel));

        panel.Children.Add(FieldLabel(folderLabel));
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBox box = _bind.TwoWay(new TextBox(), state, directoryName, directory, setDirectory);
        _bind.On(state, () => ToolTipService.SetToolTip(box, string.IsNullOrEmpty(directory()) ? null : directory()), directoryName);
        row.Children.Add(box);
        var browse = new Button { Content = L.T("Xaml.Browse") };
        Common.PageChrome.Follow(browse, _vm.BrowseDataCommand);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        panel.Children.Add(row);

        var placement = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        _bind.On(state, () => placement.Visibility = hasFiles() ? Visibility.Visible : Visibility.Collapsed, hasFilesName, directoryName);
        TextBlock placementLabel = FieldLabel(L.T("Xaml.FilePlacement"));
        placementLabel.Margin = new Thickness(0, 0, 0, 6);
        placement.Children.Add(placementLabel);
        placement.Children.Add(Segmented(L.T("Xaml.InnerRing"), L.T("Xaml.OuterRing"), state, outerName, outer, setOuter));
        var bleedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        var bleedBox = new CheckBox { Content = L.T("Xaml.OuterRingBleed"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        _bind.On(state, () => bleedBox.IsChecked = bleed(), bleedName);
        bleedBox.Click += (_, _) => setBleed(bleedBox.IsChecked == true);
        bleedRow.Children.Add(bleedBox);
        bleedRow.Children.Add(HelpHint(L.T("Xaml.OuterRingBleedHint")));
        _bind.On(state, () => bleedRow.Visibility = outer() ? Visibility.Visible : Visibility.Collapsed, outerName);
        placement.Children.Add(bleedRow);
        panel.Children.Add(placement);

        if (footer is not null)
        {
            TextBlock hint = Hint(footer);
            hint.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(hint);
        }
        return panel;
    }

    /// <summary>The WPF SegmentedControl: two exclusive options, the second one bound.</summary>
    private FrameworkElement Segmented(string first, string second, System.ComponentModel.INotifyPropertyChanged source, string property, Func<bool> get, Action<bool> set)
        => Common.PageChrome.Segmented(_bind, first, second, source, get, set, property);

    private static FrameworkElement HelpHint(string text) => Common.PageChrome.HelpHint(text);

    // ---- Canvas card ----

    private Border BuildCanvasCard()
    {
        var grid = new Grid();
        grid.Children.Add(Surface);
        var legends = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 10), Spacing = 6 };
        Border fileLegend = Legend([0xFF3385FF], out TextBlock fileText);
        fileText.Text = L.T("Xaml.FileAreaIncludingFilesystem");
        _bind.On(_vm.Tone, () => fileLegend.Visibility = _vm.Tone.HasFileRegionOverlay ? Visibility.Visible : Visibility.Collapsed,
            nameof(ToneViewModel.HasFileRegionOverlay));
        legends.Children.Add(fileLegend);
        grid.Children.Add(legends);

        var zoom = new StackPanel { Orientation = Orientation.Horizontal };
        zoom.Children.Add(IconButton(PackIconLucideKind.Minus, L.T("Xaml.ZoomOut"), Surface.ZoomOut));
        var percent = new TextBlock { MinWidth = 40, FontSize = 12, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Text = Surface.ZoomPercent };
        Surface.ZoomChanged += () => percent.Text = Surface.ZoomPercent;
        zoom.Children.Add(percent);
        zoom.Children.Add(IconButton(PackIconLucideKind.Plus, L.T("Xaml.ZoomIn"), Surface.ZoomIn));
        zoom.Children.Add(new Border { Width = 1, Height = 16, Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center, Background = Ui.Brush("DividerStrokeColorDefaultBrush") });
        Button fit = IconButton(PackIconLucideKind.RefreshCcw, L.T("Xaml.FitToWindow"), Surface.ResetView);
        ToolTipService.SetToolTip(fit, L.T("Xaml.FitToWindowOrDoubleClickEmptySpace"));
        zoom.Children.Add(fit);
        var zoomBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            Child = zoom,
        };
        ToolTipService.SetToolTip(zoomBar, L.T("Xaml.CtrlAltScrollToZoomMiddleDragToPan"));
        grid.Children.Add(zoomBar);

        Border card = Card(grid, new Thickness(0));
        Grid.SetColumn(card, 2);
        return card;
    }

    private static Border Legend(uint[] colors, out TextBlock text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < colors.Length; i++)
        {
            uint c = colors[i];
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = 12,
                Height = 12,
                RadiusX = 2,
                RadiusY = 2,
                Margin = new Thickness(0, 0, i == colors.Length - 1 ? 8 : 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c)),
            });
        }
        text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(text);
        return new Border
        {
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            Child = row,
        };
    }

    // ---- Properties card ----

    private void BuildProperties()
    {
        _propsBind.Dispose();
        _props.Children.Clear();
        TextBlock title = PanelTitle(L.T("Xaml.Properties"));
        title.Margin = new Thickness(0, 0, 0, 12);
        _props.Children.Add(title);
        if (_vm.SelectedLayer is not { } layer)
        {
            _props.Children.Add(Hint(L.T("Xaml.SelectALayerOnTheCanvasToEditIts")));
            return;
        }

        _props.Children.Add(FieldLabel(L.T("Xaml.LayerName")));
        TextBox name = _propsBind.TwoWay(new TextBox { Margin = new Thickness(0, 0, 0, 14) }, layer,
            nameof(DesignLayerViewModel.Name), () => layer.Name, v => layer.Name = v);
        _props.Children.Add(name);

        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12, Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddNumber(grid, 0, 0, "X (mm)", layer, nameof(DesignLayerViewModel.TranslateXMm), () => layer.TranslateXMm, v => layer.TranslateXMm = v, "F2");
        AddNumber(grid, 0, 1, "Y (mm)", layer, nameof(DesignLayerViewModel.TranslateYMm), () => layer.TranslateYMm, v => layer.TranslateYMm = v, "F2");
        AddNumber(grid, 1, 0, L.T("Xaml.Rotation"), layer, nameof(DesignLayerViewModel.RotationDeg), () => layer.RotationDeg, v => layer.RotationDeg = v, "F1");
        AddNumber(grid, 1, 1, L.T("Xaml.Scale"), layer, nameof(DesignLayerViewModel.ScalePercent), () => layer.ScalePercent, v => layer.ScalePercent = v, "G");
        _props.Children.Add(grid);

        TextBlock path = Hint(string.Empty);
        path.TextWrapping = TextWrapping.NoWrap;
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        _propsBind.On(layer, () =>
        {
            path.Text = layer.ImagePath;
            ToolTipService.SetToolTip(path, string.IsNullOrEmpty(layer.ImagePath) ? null : layer.ImagePath);
        }, nameof(DesignLayerViewModel.ImagePath));
        _props.Children.Add(path);
    }

    /// <summary>A numeric field written on every keystroke that parses (UpdateSourceTrigger =
    /// PropertyChanged); while the field has focus a model change that already matches the
    /// typed number does not reformat it under the caret.</summary>
    private void AddNumber(Grid grid, int row, int column, string label, System.ComponentModel.INotifyPropertyChanged source,
        string property, Func<double> get, Action<double> set, string format)
    {
        var panel = new StackPanel();
        panel.Children.Add(FieldLabel(label));
        var box = new TextBox();
        bool focused = false;
        box.GotFocus += (_, _) => focused = true;
        box.LostFocus += (_, _) =>
        {
            focused = false;
            box.Text = get().ToString(format, CultureInfo.CurrentCulture);
        };
        _propsBind.On(source, () =>
        {
            double value = get();
            if (focused && TryParse(box.Text, out double typed) && Math.Abs(typed - value) < 1e-9) return;
            string text = value.ToString(format, CultureInfo.CurrentCulture);
            if (box.Text != text) box.Text = text;
        }, property);
        box.TextChanged += (_, _) =>
        {
            if (focused && TryParse(box.Text, out double typed) && Math.Abs(typed - get()) >= 1e-9) set(typed);
        };
        panel.Children.Add(box);
        Grid.SetRow(panel, row);
        Grid.SetColumn(panel, column);
        grid.Children.Add(panel);
    }

    private static bool TryParse(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    // ---- Keys and file drops ----

    /// <summary>Arrows nudge the selected layer by 1 mm, Delete removes it, Escape clears the
    /// selection; text fields, sliders and option buttons keep their own keys.</summary>
    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_drag is not null && e.Key == VirtualKey.Escape)
        {
            FinishDrag(commit: false);
            e.Handled = true;
            return;
        }
        object? focused = FocusManager.GetFocusedElement(XamlRoot);
        if (focused is TextBox or Slider or RadioButton or ComboBox or ToggleButton or Common.SegmentedControl) return;
        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down when _vm.SelectedLayer is { } layer:
            {
                double dx = e.Key == VirtualKey.Left ? -1 : e.Key == VirtualKey.Right ? 1 : 0;
                double dy = e.Key == VirtualKey.Up ? -1 : e.Key == VirtualKey.Down ? 1 : 0;
                layer.TranslateXMm = Math.Round(layer.TranslateXMm + dx, 2);
                layer.TranslateYMm = Math.Round(layer.TranslateYMm + dy, 2);
                e.Handled = true;
                break;
            }
            case VirtualKey.Delete when _vm.SelectedLayer is not null:
                _vm.RemoveSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case VirtualKey.Escape when _vm.SelectedLayer is not null:
                _vm.SelectedLayer = null;
                e.Handled = true;
                break;
        }
    }

    // Hover checks extensions only (WPF): read once per drag on DragEnter, then reused.
    private bool _dropUseful;

    private async void OnDragEnter(object sender, DragEventArgs e)
    {
        _dropUseful = false;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            string[] paths = items.Select(item => item.Path).Where(path => !string.IsNullOrEmpty(path)).ToArray();
            _dropUseful = CanAcceptImages && paths.Any(DesignComposer.IsSupportedImagePath);
            e.AcceptedOperation = _dropUseful ? DataPackageOperation.Copy : DataPackageOperation.None;
        }
        catch { _dropUseful = false; }
        finally { deferral.Complete(); }
    }

    private bool CanAcceptImages => _vm.ImportImagesCommand.CanExecute(null);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.None;
        if (_dropUseful && e.DataView.Contains(StandardDataFormats.StorageItems) && CanAcceptImages)
            e.AcceptedOperation = DataPackageOperation.Copy;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        string[] paths;
        try
        {
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            paths = items.Select(item => item.Path).Where(path => !string.IsNullOrEmpty(path)).ToArray();
        }
        finally { deferral.Complete(); }

        if (!CanAcceptImages) return;
        string[] images = paths.Where(DesignComposer.IsSupportedImagePath).Where(File.Exists).ToArray();
        if (images.Length > 0) await _vm.ImportImagesAsync(images);
    }

    // ---- Responsive layout ----

    /// <summary>Wide: the workspace is the viewport tall, the canvas fills it and both rails
    /// scroll in their own columns. Narrow: canvas, layers/files and properties stack and the
    /// page scrolls as one surface.</summary>
    private void UpdateResponsiveLayout()
    {
        bool narrow = ActualWidth > 0 && ActualWidth < NarrowBreakpoint;
        if (_narrow != narrow)
        {
            _narrow = narrow;
            if (narrow)
            {
                _workspace.RowDefinitions[0].Height = GridLength.Auto;
                _canvasCard.Height = StackedCanvasHeight;
                _layersCard.Height = StackedLayersHeight;
                _layersCard.MaxHeight = double.PositiveInfinity;
                _leftScroll.Margin = _rightScroll.Margin = new Thickness(0, 16, 0, 0);
                _leftScroll.VerticalScrollBarVisibility = _rightScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                _workspace.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                for (int i = 1; i < 5; i++) _workspace.ColumnDefinitions[i].Width = new GridLength(0);
                Place(_canvasCard, 0, 0, 5);
                Place(_leftScroll, 1, 0, 5);
                Place(_rightScroll, 2, 0, 5);
                _leftRail.MinHeight = 0;
            }
            else
            {
                _workspace.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                _canvasCard.Height = double.NaN;
                _layersCard.Height = double.NaN;
                _leftScroll.Margin = _rightScroll.Margin = new Thickness(0);
                _leftScroll.VerticalScrollBarVisibility = _rightScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                double[] widths = [SidePanelWidth, 16, -1, 16, SidePanelWidth];
                for (int i = 0; i < 5; i++)
                    _workspace.ColumnDefinitions[i].Width = widths[i] < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i]);
                Place(_canvasCard, 0, 2, 1);
                Place(_leftScroll, 0, 0, 1);
                Place(_rightScroll, 0, 4, 1);
            }
        }
        if (narrow)
        {
            _workspace.Height = double.NaN;
            return;
        }
        // Star rows cannot size inside a scroll viewer, so the work area is pinned to the
        // viewport; the layer card gets the room the file controls leave.
        double viewport = _workScroll.ActualHeight;
        _workspace.Height = viewport > 100 ? viewport - 2 : double.NaN;
        _leftRail.MinHeight = viewport > 100 ? viewport - 2 : 0;
        double files = _lowerLeft.ActualHeight;
        _layersCard.MaxHeight = Math.Max(StackedLayersHeight, viewport - 2 - files);
    }

    private static void Place(FrameworkElement element, int row, int column, int span)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
    }
}
