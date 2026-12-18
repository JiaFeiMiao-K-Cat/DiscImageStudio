using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WpfICommand = System.Windows.Input.ICommand;

namespace DiscImageStudio.WinUI.Pages.Calibration;

/// <summary>WinUI port of the WPF CalibrationView on the same CalibrationViewModel: the three
/// phase choices, the photo monitor (toolbar in the header, one legend per step above the
/// status footer) and the three-step accordion. Wide: the work area is exactly the viewport
/// tall and the expanded step takes what the collapsed headers leave over. Narrow: the steps
/// stack below the stage and the page scrolls as one surface.</summary>
internal sealed class CalibrationPage : UserControl
{
    private const double NarrowBreakpoint = 990;
    private const double StackedStageHeight = 420;
    private const double MinimumViewportForStretch = 100;
    private const double SidePanelWidth = 224;

    private readonly CalibrationViewModel _vm;
    private readonly ShellViewModel _shell;
    private readonly Binder _bind = new();
    private readonly List<Action> _live = new();
    private bool _refreshing, _refreshAgain, _attached;

    private readonly ScrollViewer _workScroll;
    private readonly Grid _workArea = new();
    private readonly ColumnDefinition _gapColumn = new() { Width = new GridLength(16) };
    private readonly ColumnDefinition _stepsColumn = new() { Width = new GridLength(SidePanelWidth) };
    private readonly RowDefinition _stageRow = new() { Height = new GridLength(1, GridUnitType.Star) };
    private readonly Grid _stepsPanel = new();
    private readonly Border _stageCard;
    private readonly StepCard _stepOne, _stepTwo, _stepThree;
    private bool _narrowLayout = true;

    internal CalibrationPage(CalibrationViewModel vm, ShellViewModel shell, System.Windows.Input.ICommand? saveAsPreset = null)
    {
        _vm = vm;
        _shell = shell;
        var root = new Grid { Padding = PageChrome.PagePadding };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(PageChrome.CommandButton(L.T("Xaml.SaveAsPreset"), saveAsPreset ?? vm.SaveAsPresetCommand));
        BackButton = PageChrome.CommandButton(L.T("Standalone.Back"), vm.ReturnFromCalibrationCommand);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(BackButton, "CalibrationBack");
        actions.Children.Add(BackButton);
        Header = PageChrome.PageHeader(_bind, L.T("Xaml.Calibration"), L.T("Xaml.UseDiscImageStudioSBuiltInAlgorithmsTo"),
            shell.NavigateCommand, () => Workspace.Calibration, () => shell.IsProjectMode, actions);
        root.Children.Add(Header);
        // The stage rail follows project mode, as on the burn page.
        _bind.On(shell, () => PageChrome.RefreshStages(Header), nameof(ShellViewModel.IsProjectMode));

        UIElement phases = Phases();
        Grid.SetRow((FrameworkElement)phases, 1);
        root.Children.Add(phases);

        Canvas = new CalibrationCanvas(vm) { Margin = new Thickness(1, 0, 1, 0), MinHeight = 120 };
        _stageCard = Stage();
        _stepOne = new StepCard(1, StepOneBody()) { Margin = new Thickness(0, 0, 0, 12) };
        _stepTwo = new StepCard(2, StepTwoBody()) { Margin = new Thickness(0, 0, 0, 12) };
        _stepThree = new StepCard(3, StepThreeBody());
        _stepOne.Title = L.T("Xaml.CreateCalibrationDisc");
        _stepTwo.Title = L.T("Xaml.RectifyPhoto");
        _stepOne.ExpandedChanged += v => vm.StepOneExpanded = v;
        _stepTwo.ExpandedChanged += v => vm.StepTwoExpanded = v;
        _stepThree.ExpandedChanged += v => vm.StepThreeExpanded = v;
        Live(() =>
        {
            _stepOne.State = vm.StepOneState;
            _stepTwo.State = vm.StepTwoState;
            _stepThree.State = vm.StepThreeState;
            if (_stepOne.IsExpanded != vm.StepOneExpanded) _stepOne.IsExpanded = vm.StepOneExpanded;
            if (_stepTwo.IsExpanded != vm.StepTwoExpanded) _stepTwo.IsExpanded = vm.StepTwoExpanded;
            if (_stepThree.IsExpanded != vm.StepThreeExpanded) _stepThree.IsExpanded = vm.StepThreeExpanded;
            _stepThree.Title = L.T(vm.IsIntermediateMode ? "HalfDisc.Stage" : vm.IsCoarseMode ? "Xaml.CoarseCalibrationPhase" : "Xaml.FineCalibrationPhase");
            UpdateStepRows();
        });

        _stepsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stepsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stepsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stepsPanel.Children.Add(_stepOne);
        Grid.SetRow(_stepTwo, 1);
        _stepsPanel.Children.Add(_stepTwo);
        Grid.SetRow(_stepThree, 2);
        _stepsPanel.Children.Add(_stepThree);

        _workArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _workArea.ColumnDefinitions.Add(_gapColumn);
        _workArea.ColumnDefinitions.Add(_stepsColumn);
        _workArea.RowDefinitions.Add(_stageRow);
        _workArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workArea.Children.Add(_stageCard);
        Grid.SetColumn(_stepsPanel, 2);
        _workArea.Children.Add(_stepsPanel);
        _workScroll = new ScrollViewer
        {
            Content = _workArea,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _workScroll.SizeChanged += (_, _) => UpdateResponsiveLayout();
        Grid.SetRow(_workScroll, 2);
        root.Children.Add(_workScroll);
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        ActualThemeChanged += (_, _) => Refresh();

        Content = root;
        Loaded += (_, _) =>
        {
            Attach();
            vm.SetTargetPreviewVisible(true);
            UpdateResponsiveLayout();
        };
        Unloaded += (_, _) =>
        {
            Detach();
            vm.SetTargetPreviewVisible(false);
        };
        Refresh();
    }

    internal Grid Header { get; }

    internal Button BackButton { get; }

    internal CalibrationCanvas Canvas { get; }

    internal StepCard StepOne => _stepOne;

    internal StepCard StepTwo => _stepTwo;

    internal StepCard StepThree => _stepThree;

    // ---- Live bindings: every view-model change re-reads the derived state, the way the
    // WPF bindings re-evaluate (many calibration properties are computed). ----

    private void Live(Action apply)
    {
        _live.Add(apply);
        apply();
    }

    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        _vm.PropertyChanged += OnSourceChanged;
        _vm.Parameters.PropertyChanged += OnSourceChanged;
        _shell.PropertyChanged += OnShellChanged;
        Refresh();
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _vm.PropertyChanged -= OnSourceChanged;
        _vm.Parameters.PropertyChanged -= OnSourceChanged;
        _shell.PropertyChanged -= OnShellChanged;
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.IsBusy) or null or "") OnSourceChanged(sender, e);
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess) Refresh();
        else DispatcherQueue.TryEnqueue(Refresh);
    }

    private void Refresh()
    {
        if (_refreshing) { _refreshAgain = true; return; }
        _refreshing = true;
        try
        {
            int passes = 0;
            do
            {
                _refreshAgain = false;
                foreach (Action apply in _live.ToArray()) apply();
            }
            while (_refreshAgain && ++passes < 3);
        }
        finally { _refreshing = false; }
    }

    private T Gate<T>(T element, Func<bool> open) where T : UIElement
    {
        Live(() => PageChrome.Show(element, open()));
        return element;
    }

    private TextBlock LiveText(Func<string> text, bool hint = false, double bottom = 8)
    {
        TextBlock block = hint ? PageChrome.Hint(string.Empty) : Text(string.Empty);
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, 0, 0, bottom);
        Live(() => block.Text = text() ?? string.Empty);
        return block;
    }

    private static TextBlock Text(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    private static TextBlock HintText(string text, double bottom = 8)
    {
        TextBlock block = PageChrome.Hint(text);
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, 0, 0, bottom);
        return block;
    }

    private CheckBox Check(string text, Func<bool> get, Action<bool> set, Func<bool>? enabled = null)
    {
        var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, text);
        Live(() =>
        {
            bool value = get();
            if (box.IsChecked != value) box.IsChecked = value;
            if (enabled is not null) box.IsEnabled = enabled();
        });
        box.Click += (_, _) => set(box.IsChecked == true);
        return box;
    }

    private TextBox Box(Func<string> get, Action<string> set, string automationName)
    {
        var box = new TextBox();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, automationName);
        Live(() =>
        {
            string value = get() ?? string.Empty;
            if (box.Text != value) box.Text = value;
        });
        box.TextChanged += (_, _) =>
        {
            if (box.Text != (get() ?? string.Empty)) set(box.Text);
        };
        return box;
    }

    /// <summary>One field per disc family; only the selected setup family's box shows.</summary>
    private Grid FamilyBox(string name, (Func<string> Get, Action<string> Set) cd, (Func<string> Get, Action<string> Set) dvd, (Func<string> Get, Action<string> Set) bd)
    {
        var grid = new Grid();
        grid.Children.Add(Gate(Box(cd.Get, cd.Set, name), () => _vm.IsCdSetup));
        grid.Children.Add(Gate(Box(dvd.Get, dvd.Set, name), () => _vm.IsDvdSetup));
        grid.Children.Add(Gate(Box(bd.Get, bd.Set, name), () => _vm.IsBluRaySetup));
        return grid;
    }

    /// <summary>A combo box over a view-model list: refilled when the items or their labels
    /// change, selection pushed both ways.</summary>
    private ComboBox Combo<T>(Func<IReadOnlyList<T>?> items, Func<T, string> display, Func<IReadOnlyList<T>, int> selectedIndex,
        Action<T, int> choose, string? automationName = null) where T : class
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        if (automationName is not null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(combo, automationName);
        var current = new List<T>();
        var labels = new List<string>();
        bool pushing = false;
        Live(() =>
        {
            pushing = true;
            try
            {
                var now = new List<T>(items() ?? []);
                var nowLabels = now.Select(display).ToList();
                if (!now.SequenceEqual(current) || !nowLabels.SequenceEqual(labels))
                {
                    current = now;
                    labels = nowLabels;
                    combo.Items.Clear();
                    foreach (string label in labels) combo.Items.Add(new ComboBoxItem { Content = label });
                }
                int index = selectedIndex(current);
                if (combo.SelectedIndex != index) combo.SelectedIndex = index;
            }
            finally { pushing = false; }
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (pushing || combo.SelectedIndex < 0 || combo.SelectedIndex >= current.Count) return;
            if (combo.SelectedIndex == selectedIndex(current)) return;
            choose(current[combo.SelectedIndex], combo.SelectedIndex);
        };
        return combo;
    }

    private ComboBox Combo<T>(Func<IReadOnlyList<T>?> items, Func<T, string> display, Func<T?> selected, Action<T> select, string? automationName = null) where T : class
        => Combo(items, display, list => selected() is { } chosen ? IndexOf(list, chosen) : -1, (item, _) => select(item), automationName);

    private static int IndexOf<T>(IReadOnlyList<T> list, T item)
    {
        for (int i = 0; i < list.Count; i++)
            if (Equals(list[i], item)) return i;
        return -1;
    }

    private static Button Command(string text, WpfICommand command, string? style = null, bool stretch = false, double bottom = 0)
    {
        Button button = PageChrome.CommandButton(text, command, style: style);
        button.HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 0, 0, bottom);
        return button;
    }

    private static Button Accent(string text, WpfICommand command, bool stretch = false, double bottom = 0)
        => Command(text, command, "AccentButtonStyle", stretch, bottom);

    private static WrapPanel Row(params UIElement[] items)
    {
        var row = new WrapPanel();
        foreach (UIElement item in items)
        {
            if (item is FrameworkElement element && element.Margin == default) element.Margin = new Thickness(0, 0, 8, 4);
            row.Children.Add(item);
        }
        return row;
    }

    private static TextBlock Label(string text, double top = 0)
    {
        TextBlock label = PageChrome.FieldLabel(text);
        label.Margin = new Thickness(0, top, 0, 6);
        return label;
    }

    // ---- Phase choice ----

    private UIElement Phases()
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(Phase(L.T("Xaml.CoarseCalibrationPhase"), L.T("Xaml.CoarseCalibrationPurpose"), _vm.SelectCoarseModeCommand, () => _vm.IsCoarseMode, 28));
        panel.Children.Add(Phase(L.T("HalfDisc.Stage"), L.T("HalfDisc.Purpose"), _vm.SelectIntermediateModeCommand, () => _vm.IsIntermediateMode, 28));
        panel.Children.Add(Phase(L.T("Xaml.FineCalibrationPhase"), L.T("Xaml.FineCalibrationPurpose"), _vm.SelectFineModeCommand, () => _vm.IsFineMode, 0));
        return panel;
    }

    private RadioButton Phase(string title, string purpose, WpfICommand command, Func<bool> isChecked, double right)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(PageChrome.Hint(purpose));
        var radio = new RadioButton { Content = content, GroupName = "CalibrationPhase", Margin = new Thickness(0, 0, right, 6) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, title);
        // One-way: the command decides; the radio shows the view model's stage.
        radio.Click += (_, _) =>
        {
            if (command.CanExecute(null)) command.Execute(null);
            Refresh();
        };
        Live(() =>
        {
            bool value = isChecked();
            if (radio.IsChecked != value) radio.IsChecked = value;
            radio.IsEnabled = command.CanExecute(null);
        });
        return radio;
    }

    // ---- Stage monitor ----

    private Border Stage()
    {
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        toolbar.Children.Add(IconButton(PackIconLucideKind.Minus, L.T("Xaml.ZoomOut"), () => Canvas.ZoomBy(1 / 1.3), 4));
        toolbar.Children.Add(IconButton(PackIconLucideKind.Plus, L.T("Xaml.ZoomIn"), () => Canvas.ZoomBy(1.3), 8));
        var fit = new Button { Content = L.T("Xaml.FitToWindow"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        fit.Click += (_, _) => Canvas.ResetView();
        toolbar.Children.Add(fit);
        var zoom = new TextBlock { FontSize = 13, MinWidth = 42, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Text = Canvas.ViewDescription };
        toolbar.Children.Add(zoom);
        CheckBox target = Check(L.T("Xaml.ShowBurnPattern"), () => _vm.ShowTargetPreview, v => _vm.ShowTargetPreview = v);
        target.Margin = new Thickness(0, 0, 8, 0);
        target.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(target);
        CheckBox rectified = Check(L.T("Xaml.ShowRectifiedPreview"), () => _vm.PreviewRectification, v => _vm.PreviewRectification = v, () => _vm.IsRectificationReady);
        rectified.Margin = new Thickness(0, 0, 8, 0);
        rectified.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(Gate(rectified, () => _vm.IsPhotoStep));
        CheckBox overlay = Check(L.T("Xaml.OverlayFittedCurves"), () => _vm.ShowPrediction, v => _vm.ShowPrediction = v);
        overlay.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(Gate(overlay, () => _vm.IsLineFitStep));

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(Canvas);
        string? tip = null;
        Live(() =>
        {
            // Hidden, not collapsed: the stage keeps its size behind the new-target hint.
            bool hidden = _vm.NeedsStageTarget;
            Canvas.Opacity = hidden ? 0 : 1;
            Canvas.IsHitTestVisible = !hidden;
            string now = _vm.IsRingStep && _vm.ThreePointMode ? L.T("Xaml.CoarseRingPointStatus")
                : _vm.IsRingStep ? _vm.RingOperationHint
                : _vm.IsClockStep ? L.T("Clock.DirectionHint")
                : _vm.IsRadialArcStep ? L.T("Arc.CanvasHint")
                : L.T("Xaml.ScrollToZoomRightDragToPanDragPoints");
            if (now != tip) { tip = now; ToolTipService.SetToolTip(Canvas, now); }
        });
        TextBlock newTarget = Text(L.T("Stages.NewTargetHint"));
        newTarget.HorizontalAlignment = HorizontalAlignment.Center;
        newTarget.VerticalAlignment = VerticalAlignment.Center;
        newTarget.Margin = new Thickness(18);
        body.Children.Add(Gate(newTarget, () => _vm.NeedsStageTarget));
        StackPanel legends = Legends();
        Grid.SetRow(legends, 1);
        body.Children.Add(legends);

        Border card = PageChrome.MonitorCard(out TextBlock title, out _, out TextBlock status, out Border statusBand, body, toolbar, PackIconLucideKind.Image);
        title.Text = L.T("Xaml.CalibrationPhoto");
        void Describe()
        {
            zoom.Text = Canvas.ViewDescription;
            status.Text = Canvas.SelectionDescription;
            PageChrome.Show(statusBand, !string.IsNullOrWhiteSpace(status.Text));
        }
        Canvas.DescriptionsChanged += Describe;
        Describe();
        return card;
    }

    private static Button IconButton(PackIconLucideKind kind, string name, Action click, double right)
    {
        var button = new Button
        {
            Content = Ui.Icon(kind, 16, Ui.Brush("TextFillColorSecondaryBrush")),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, right, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = PageChrome.Transparent,
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private StackPanel Legends()
    {
        var panel = new StackPanel { Margin = new Thickness(12, 8, 12, 10) };
        panel.Children.Add(Gate(LegendText(L.T("Arc.CanvasHint")), () => _vm.IsRadialArcStep));
        panel.Children.Add(Gate(LegendText(L.T("Clock.Legend")), () => _vm.IsClockStep));
        panel.Children.Add(Gate(Row(
            LegendEntry(0xFF74C0FF, 0xFF0B66D0, L.T("Xaml.PhysicalOuterEdge")),
            LegendEntry(0xFFF5A524, 0xFFB45309, L.T("Xaml.PhysicalInnerEdge"))), () => _vm.IsPhotoStep));

        var segment = Combo(() => _vm.BoundarySegmentChoices, c => c.Label,
            list => IndexWhere(list, c => c.Id == _vm.SelectedTraceArm), (c, _) => _vm.SelectedTraceArm = c.Id, L.T("HalfDisc.CurrentSegment"));
        segment.MinWidth = 138;
        segment.HorizontalAlignment = HorizontalAlignment.Left;
        var segments = Row(segment,
            PageChrome.CommandButton(L.T("HalfDisc.AddSegment"), _vm.AddBoundarySegmentCommand),
            PageChrome.CommandButton(L.T("HalfDisc.DeleteSegment"), _vm.DeleteBoundarySegmentCommand));
        var deletePoint = new Button { Content = L.T("Xaml.DeletePoint") };
        deletePoint.Click += (_, _) => Canvas.RemoveSelectedTracePoint();
        TextBlock summary = Text(string.Empty);
        summary.VerticalAlignment = VerticalAlignment.Center;
        summary.Margin = new Thickness(0, 0, 16, 4);
        Live(() => summary.Text = _vm.TraceSummary);
        StackPanel outliers = LegendEntry(0xFFC42B48, 0xFFD61F4E, L.T("Xaml.LargeDeviation"));
        panel.Children.Add(Gate(Row(
            Gate(segments, () => _vm.IsBoundarySegmentStep),
            deletePoint,
            PageChrome.CommandButton(L.T("Xaml.ClearCurves"), _vm.ClearTracesCommand),
            summary,
            LegendEntry(0xFF22D3EE, 0xFF0891B2, L.T("Xaml.Photograph")),
            LegendEntry(0xFFFFA94D, 0xFFC2410C, L.T("Xaml.Prediction")),
            Gate(outliers, () => _vm.HasOutlierPoints)), () => _vm.IsLineFitStep));

        var angleLabel = LegendText(L.T("Xaml.CoarseRingOrientation"));
        angleLabel.VerticalAlignment = VerticalAlignment.Center;
        angleLabel.Margin = new Thickness(0, 0, 8, 4);
        var angle = new Slider { Minimum = 0, Maximum = 180, Width = 104, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 4) };
        ToolTipService.SetToolTip(angle, L.T("Xaml.CoarseRingRotateHint"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(angle, L.T("Xaml.CoarseRingOrientation"));
        angle.ValueChanged += (_, e) => Canvas.RingAngleDegrees = e.NewValue;
        var removeRing = new Button { Content = L.T("Xaml.CoarseRingRemove") };
        removeRing.Click += (_, _) => Canvas.RemoveSelectedRing();
        var dragRow = Row(angleLabel, angle, removeRing);

        TextBlock pickerLabel = LegendText(string.Empty);
        pickerLabel.VerticalAlignment = VerticalAlignment.Center;
        pickerLabel.Margin = new Thickness(0, 0, 8, 4);
        Live(() => pickerLabel.Text = _vm.RingPickerLabel);
        var picker = Combo(() => _vm.RingChoices, c => c.Label,
            list => IndexWhere(list, c => c.Index == _vm.SelectedRingIndex), (c, _) => _vm.SelectedRingIndex = c.Index);
        picker.MinWidth = 80;
        picker.HorizontalAlignment = HorizontalAlignment.Left;
        picker.Margin = new Thickness(0, 0, 12, 4);
        Live(() => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, _vm.RingPickerLabel));
        Button restartRay = PageChrome.CommandButton(string.Empty, _vm.RestartBandRayCommand);
        Live(() => restartRay.Content = _vm.RestartBandRayLabel);
        var pickRow = Row(pickerLabel, picker,
            Gate(Row(PageChrome.CommandButton(L.T("Xaml.CoarseRingUndoPoint"), _vm.UndoRingPointCommand),
                PageChrome.CommandButton(L.T("Xaml.CoarseRingRestartPoints"), _vm.RestartRingPointsCommand)), () => _vm.ThreePointMode),
            Gate(Row(PageChrome.CommandButton(L.T("BandEdges.RedoEdge"), _vm.RemoveSelectedBandEdgeCommand), restartRay), () => _vm.IsBandRayMode));
        var rings = new StackPanel();
        rings.Children.Add(Gate(dragRow, () => _vm.IsDragRingMode));
        rings.Children.Add(Gate(pickRow, () => !_vm.IsDragRingMode));
        panel.Children.Add(Gate(rings, () => _vm.IsRingStep));
        return panel;
    }

    private static int IndexWhere<T>(IReadOnlyList<T> list, Func<T, bool> match)
    {
        for (int i = 0; i < list.Count; i++)
            if (match(list[i])) return i;
        return -1;
    }

    private static TextBlock LegendText(string text) => new()
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Ui.Brush("TextFillColorPrimaryBrush"),
    };

    private StackPanel LegendEntry(uint dark, uint light, string text)
    {
        var entry = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 4) };
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        Live(() =>
        {
            uint argb = ActualTheme == ElementTheme.Light ? light : dark;
            dot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        });
        entry.Children.Add(dot);
        TextBlock label = LegendText(text);
        label.VerticalAlignment = VerticalAlignment.Center;
        entry.Children.Add(label);
        return entry;
    }

    // ---- Step 1: create the calibration disc ----

    private UIElement StepOneBody()
    {
        DiscParametersState p = _vm.Parameters;
        var panel = new StackPanel();
        var setup = new StackPanel();

        var typeGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        typeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        typeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        typeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        typeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        typeGrid.Children.Add(PageChrome.FieldLabel(L.T("Xaml.DiscType")));
        TextBlock presetLabel = PageChrome.FieldLabel(L.T("CalibrationMedia.Preset"));
        Grid.SetColumn(presetLabel, 1);
        typeGrid.Children.Add(presetLabel);
        ComboBox type = Combo(() => _vm.DiscTypeChoices, t => t, () => _vm.SelectedDiscType, t => _vm.SelectedDiscType = t, L.T("Xaml.DiscType"));
        Grid.SetRow(type, 1);
        typeGrid.Children.Add(type);
        var presets = new Grid();
        presets.Children.Add(Gate(Combo(() => p.CdPresets, x => x.DisplayName, () => p.SelectedCdPreset, x => p.SelectedCdPreset = x, L.T("CalibrationMedia.Preset")), () => _vm.IsCdSetup));
        presets.Children.Add(Gate(Combo(() => p.DvdPresets, x => x.DisplayName, () => p.SelectedDvdPreset, x => p.SelectedDvdPreset = x, L.T("CalibrationMedia.Preset")), () => _vm.IsDvdSetup));
        presets.Children.Add(Gate(Combo(() => p.BluRayPresets, x => x.DisplayName, () => p.SelectedBluRayPreset, x => p.SelectedBluRayPreset = x, L.T("CalibrationMedia.Preset")), () => _vm.IsBluRaySetup));
        Grid.SetRow(presets, 1);
        Grid.SetColumn(presets, 1);
        typeGrid.Children.Add(presets);
        setup.Children.Add(typeGrid);

        var inner = new StackPanel();
        inner.Children.Add(PageChrome.FieldLabel(L.T("Xaml.InnerRadiusMm")));
        inner.Children.Add(FamilyBox(L.T("Xaml.InnerRadiusMm"),
            (() => p.CdInnerRadius, v => p.CdInnerRadius = v), (() => p.DvdInnerRadius, v => p.DvdInnerRadius = v), (() => p.BdInnerRadius, v => p.BdInnerRadius = v)));
        var outer = new StackPanel();
        outer.Children.Add(PageChrome.FieldLabel(L.T("Xaml.OuterRadiusMm")));
        outer.Children.Add(FamilyBox(L.T("Xaml.OuterRadiusMm"),
            (() => p.CdOuterRadius, v => p.CdOuterRadius = v), (() => p.DvdOuterRadius, v => p.DvdOuterRadius = v), (() => p.BdOuterRadius, v => p.BdOuterRadius = v)));
        Grid radii = PageChrome.Columns(8, inner, outer);
        radii.Margin = new Thickness(0, 0, 0, 8);
        setup.Children.Add(radii);

        setup.Children.Add(PageChrome.FieldLabel(L.T("Xaml.GeometryTotalSectors")));
        var sectors = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 4) };
        sectors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sectors.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sectors.Children.Add(FamilyBox(L.T("Xaml.GeometryTotalSectors"),
            (() => p.CdSectors, v => p.CdSectors = v), (() => p.DvdTotalSectors, v => p.DvdTotalSectors = v), (() => p.BdTotalSectors, v => p.BdTotalSectors = v)));
        Button read = PageChrome.CommandButton(L.T("CalibrationMedia.ReadButton"), _vm.ReadDiscSectorsCommand);
        ToolTipService.SetToolTip(read, L.T("CalibrationMedia.ReadHint"));
        Grid.SetColumn(read, 1);
        sectors.Children.Add(read);
        setup.Children.Add(sectors);

        setup.Children.Add(PageChrome.FieldLabel(L.T("Xaml.UsableSectors")));
        Grid usable = FamilyBox(L.T("Xaml.UsableSectors"),
            (() => p.CdUsableSectors, v => p.CdUsableSectors = v), (() => p.DvdUsableSectors, v => p.DvdUsableSectors = v), (() => p.BdUsableSectors, v => p.BdUsableSectors = v));
        usable.Margin = new Thickness(0, 0, 0, 4);
        ToolTipService.SetToolTip(usable, L.T("Xaml.UsableSectorsHint"));
        setup.Children.Add(usable);
        ComboBox recorder = Combo(() => _vm.CapacityRecorders, d => d.DisplayName, () => _vm.SelectedCapacityRecorder, d => _vm.SelectedCapacityRecorder = d, L.T("Xaml.Recorder"));
        recorder.Margin = new Thickness(0, 4, 0, 4);
        setup.Children.Add(Gate(recorder, () => _vm.HasRecorderChoice));
        TextBlock capacityStatus = LiveText(() => _vm.CapacityStatus, hint: true, bottom: 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(capacityStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        setup.Children.Add(capacityStatus);

        var encoding = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        encoding.Children.Add(Gate(Check(L.T("CalibrationMedia.CdInterleave"), () => p.CdInterleave, v => p.CdInterleave = v), () => _vm.IsCdSetup));
        StackPanel compatibility = PageChrome.DvdReadCompatibility(_bind, p,
            () => p.DvdReadCompatibility, v => p.DvdReadCompatibility = v,
            () => p.DvdReadCompatibilityMode, v => p.DvdReadCompatibilityMode = v, () => true,
            nameof(DiscParametersState.DvdReadCompatibility), nameof(DiscParametersState.DvdReadCompatibilityMode));
        compatibility.Margin = new Thickness(0, 0, 0, 10);
        encoding.Children.Add(Gate(compatibility, () => _vm.IsDvdSetup));
        encoding.Children.Add(PageChrome.FieldLabel(L.T("Xaml.LinearTerm")));
        encoding.Children.Add(Box(() => _vm.SetupPitchLinear, v => _vm.SetupPitchLinear = v, L.T("Xaml.LinearTerm")));
        encoding.Children.Add(PageChrome.FieldLabel(L.T("Xaml.QuadraticTerm")));
        encoding.Children.Add(Box(() => _vm.SetupPitchQuadratic, v => _vm.SetupPitchQuadratic = v, L.T("Xaml.QuadraticTerm")));
        encoding.Children.Add(PageChrome.FieldLabel(L.T("Xaml.CubicTerm")));
        encoding.Children.Add(Box(() => _vm.SetupPitchCubic, v => _vm.SetupPitchCubic = v, L.T("Xaml.CubicTerm")));
        encoding.Children.Add(Gate(Check(L.T("Xaml.Invert3T6TMapping"), () => p.BdInvertMapping, v => p.BdInvertMapping = v), () => _vm.IsBluRaySetup));
        setup.Children.Add(PageChrome.AutoScroll(new Expander
        {
            Header = L.T("CalibrationMedia.Encoding"),
            Content = encoding,
            Margin = new Thickness(0, 4, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }));

        // The setup fields are read-only while a job runs.
        var busyGate = new ContentControl
        {
            Content = setup,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = false,
        };
        Live(() => busyGate.IsEnabled = !_vm.IsBusy);
        panel.Children.Add(busyGate);

        panel.Children.Add(Gate(LiveText(() => _vm.CoarseSetupHint, hint: true), () => _vm.IsCoarseMode));
        Button create = Accent(string.Empty, _vm.CreateTargetCommand, stretch: true, bottom: 10);
        Live(() => create.Content = L.T(_vm.IsIntermediateMode ? "HalfDisc.Create" : _vm.IsCoarseMode ? "CalibrationArt.CreateCoarse" : "CalibrationArt.CreateFine"));
        CreateButton = create;
        panel.Children.Add(create);
        panel.Children.Add(LiveText(() => _vm.TargetSummary, hint: true, bottom: 10));
        panel.Children.Add(Gate(Text(L.T("Stages.NewTargetHint")), () => _vm.NeedsStageTarget));

        // Two delivery paths, named by what the user does next: burn here, or take a
        // generated file to another burner.
        panel.Children.Add(Label(L.T("Xaml.Burn"), 14));
        Button stream = Command(L.T("Xaml.OpenStreamingBurn"), _vm.StreamBurnCommand);
        ToolTipService.SetToolTip(stream, L.T("Xaml.OpenBurnToSelectARecorderAndConfirmWriting"));
        panel.Children.Add(stream);
        panel.Children.Add(Label(L.T("Xaml.ExternalBurning"), 14));
        panel.Children.Add(HintText(L.T("Xaml.GenerateAnImageOrAudioTrackForExternalBurning")));
        StackPanel output = PageChrome.PathField(_bind, _vm, nameof(CalibrationViewModel.OutputPath),
            () => _vm.OutputPath, v => _vm.OutputPath = v, () => string.Empty, null, L.T("Xaml.ChooseLocation"),
            () => { if (_vm.BrowseOutputCommand.CanExecute(null)) _vm.BrowseOutputCommand.Execute(null); });
        output.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(output);
        Button png = PageChrome.CommandButton(string.Empty, _vm.ExportPngCommand);
        Live(() => png.Content = L.T(_vm.HasClockTarget || _vm.HasWideBandTarget ? "Clock.ExportPreview" : "Xaml.ExportPatternPNG"));
        WrapPanel generate = Row(PageChrome.CommandButton(L.T("Xaml.GenerateImageTrack"), _vm.GenerateImageCommand), png);
        generate.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(generate);
        panel.Children.Add(PageChrome.AutoScroll(new Expander
        {
            Header = L.T("Xaml.CalibrationSessionAdvanced"),
            Content = Row(PageChrome.CommandButton(L.T("Xaml.SaveCalibrationSession"), _vm.SaveSessionCommand),
                PageChrome.CommandButton(L.T("Xaml.OpenCalibrationSession"), _vm.OpenSessionCommand)),
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }));
        return panel;
    }

    internal Button? CreateButton { get; private set; }

    // ---- Step 2: rectify the photo ----

    private UIElement StepTwoBody()
    {
        var panel = new StackPanel();
        panel.Children.Add(HintText(L.T("Xaml.PhotoCalibrationFeatures")));
        panel.Children.Add(Accent(L.T("Xaml.ImportDiscPhoto"), _vm.ImportPhotoCommand, stretch: true, bottom: 8));
        var size = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 10) };
        size.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        size.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock sizeLabel = Text(L.T("Xaml.DiscSize"));
        sizeLabel.VerticalAlignment = VerticalAlignment.Center;
        size.Children.Add(sizeLabel);
        ComboBox sizes = Combo(() => _vm.PhysicalDiscSizeChoices, s => s.Label, () => _vm.SelectedPhysicalDiscSize, s => _vm.SelectedPhysicalDiscSize = s, L.T("Xaml.DiscSize"));
        Grid.SetColumn(sizes, 1);
        size.Children.Add(sizes);
        panel.Children.Add(size);
        panel.Children.Add(Command(L.T("Xaml.CalculateRectification"), _vm.RectifyPhotoCommand, stretch: true, bottom: 8));
        var confirmGate = new ContentControl
        {
            Content = Accent(L.T("Xaml.ConfirmRectifiedPhoto"), _vm.ConfirmRectificationCommand, stretch: true),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = false,
        };
        Live(() => confirmGate.IsEnabled = _vm.IsRectificationReady);
        panel.Children.Add(confirmGate);
        TextBlock summary = LiveText(() => _vm.RectificationSummary, hint: true, bottom: 0);
        summary.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(summary);
        return panel;
    }

    // ---- Step 3: the phase's measurement ----

    private UIElement StepThreeBody()
    {
        var panel = new StackPanel();
        panel.Children.Add(Command(L.T("Xaml.BackToPhotoCorrection"), _vm.BackToPhotoCommand, stretch: true, bottom: 10));
        panel.Children.Add(Gate(RadialArcPanel(), () => _vm.IsRadialArcStep));
        panel.Children.Add(Gate(ClockPanel(), () => _vm.IsClockStep));
        panel.Children.Add(Gate(RingPanel(), () => _vm.IsRingStep));
        panel.Children.Add(Gate(HintText(L.T("Arc.FineHint"), 0), () => _vm.HasRadialArcTarget && _vm.IsFineMode));
        panel.Children.Add(Gate(HintText(L.T("WideBands.FineHint"), 0), () => _vm.HasWideBandTarget && _vm.IsFineMode));
        panel.Children.Add(Gate(HintText(L.T("Clock.FineHint"), 0), () => _vm.HasClockTarget && _vm.IsFineMode));
        panel.Children.Add(Gate(LineFitPanel(), () => _vm.IsLineFitStep));
        return panel;
    }

    private StackPanel RadialArcPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(HintText(L.T("Arc.Instructions")));
        panel.Children.Add(PageChrome.FieldLabel(L.T("Arc.Segment")));
        ComboBox band = Combo(() => _vm.ArcBandNames, b => b.Label, _ => _vm.SelectedArcBand, (_, i) => _vm.SelectedArcBand = i, L.T("Arc.Segment"));
        band.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(band);
        panel.Children.Add(PageChrome.FieldLabel(L.T("Arc.Direction")));
        ComboBox direction = Combo(() => _vm.ArcDirections, d => d.Label,
            list => IndexWhere(list, d => d.Value == _vm.SelectedArcDirection), (d, _) => _vm.SelectedArcDirection = d.Value, L.T("Arc.Direction"));
        direction.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(direction);
        panel.Children.Add(Command(L.T("Xaml.CoarseRingUndoPoint"), _vm.UndoArcLengthPointCommand, bottom: 6));
        panel.Children.Add(LiveText(() => _vm.ArcMeasurementSummary, bottom: 6));
        CheckBox complete = Check(L.T("Arc.Confirm"), () => _vm.ArcComplete, v => _vm.ArcComplete = v, () => _vm.CanConfirmArc);
        complete.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(complete);
        panel.Children.Add(Accent(L.T("Arc.Solve"), _vm.SolveArcLengthsCommand, bottom: 8));
        panel.Children.Add(LiveText(() => _vm.ArcFitSummary, hint: true));
        panel.Children.Add(Command(L.T("CalibrationMedia.ApplyRadii"), _vm.ApplyArcLengthsCommand));
        return panel;
    }

    private StackPanel ClockPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(HintText(L.T("Clock.Aim")));
        Button read = PageChrome.CommandButton(L.T("Clock.Read"), _vm.ReadClockCommand, style: "AccentButtonStyle");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(read, "ReadClock");
        WrapPanel row = Row(read, PageChrome.CommandButton(L.T("Xaml.CancelCalculation"), _vm.CancelCommand));
        row.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(row);
        TextBlock clockSummary = LiveText(() => _vm.ClockReadSummary);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(clockSummary, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        panel.Children.Add(clockSummary);
        panel.Children.Add(Command(L.T("Xaml.UseVerifiedRadii"), _vm.ApplyClockCommand));
        return panel;
    }

    private StackPanel RingPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(Gate(LiveText(() => _vm.RingBoundaryInstructions, hint: true), () => _vm.HasWideBandTarget));
        CheckBox three = Check(L.T("Xaml.CoarseRingThreePoints"), () => _vm.ThreePointMode, v => _vm.ThreePointMode = v);
        three.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(Gate(three, () => !_vm.HasWideBandTarget));
        panel.Children.Add(LiveText(() => _vm.RingOperationHint, hint: true));
        panel.Children.Add(Gate(LiveText(() => _vm.BandRaySummary), () => _vm.IsBandRayMode));
        panel.Children.Add(Gate(LiveText(() => _vm.RingPointSummary), () => _vm.ThreePointMode));
        panel.Children.Add(LiveText(() => _vm.CoarseSummary, bottom: 10));
        panel.Children.Add(Gate(LiveText(() => _vm.BandIntervalSummary, hint: true), () => _vm.HasWideBandTarget));
        Button solve = Accent(string.Empty, _vm.SolveRingsCommand, bottom: 8);
        Live(() => solve.Content = _vm.RingSolveLabel);
        panel.Children.Add(solve);
        panel.Children.Add(Command(L.T("CalibrationMedia.ApplyRadii"), _vm.ApplyCoarseParametersCommand));
        var verify = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        verify.Children.Add(Command(L.T("Xaml.VerifySectorScale"), _vm.VerifySectorScaleCommand));
        TextBlock check = LiveText(() => _vm.SectorCheckSummary, hint: true);
        check.Margin = new Thickness(0, 6, 0, 8);
        verify.Children.Add(check);
        verify.Children.Add(Command(L.T("Xaml.UseVerifiedRadii"), _vm.ApplyVerifiedScaleCommand));
        panel.Children.Add(Gate(verify, () => _vm.CanVerifySectorScale));
        return panel;
    }

    private StackPanel LineFitPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(LiveText(() => _vm.FineInitialSummary));
        panel.Children.Add(Gate(Command(L.T("Xaml.UseMeasuredRingSeed"), _vm.UseRingSeedCommand, bottom: 8), () => _vm.HasAvailableRingSeed && !_vm.HasAcceptedRingSeed));
        panel.Children.Add(Gate(Command(L.T("Xaml.RestoreFineInitial"), _vm.ClearRingSeedCommand, bottom: 8), () => _vm.HasAcceptedRingSeed));
        panel.Children.Add(LiveText(() => _vm.TraceMarkingHint, hint: true));
        panel.Children.Add(Gate(HintText(L.T("CalibrationArt.FineSpine")), () => _vm.Target?.HasAngularReference == true));
        var pitch = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        CheckBox fitPitch = Check(L.T("Xaml.FitCubicDVDTrackPitch"), () => _vm.FitDvdPitch, v => _vm.FitDvdPitch = v);
        fitPitch.Margin = new Thickness(0, 0, 0, 8);
        pitch.Children.Add(fitPitch);
        pitch.Children.Add(HintText(L.T("Xaml.CubicTrackPitchPointRequirement"), 0));
        panel.Children.Add(Gate(pitch, () => _vm.CanFitDvdPitch));

        // Auto is the useful default; a manual bound is a diagnostic escape hatch, so it
        // lives folded. The header still names the current mode.
        var range = new StackPanel();
        range.Children.Add(Combo(() => _vm.ActiveSearchRangeChoices, r => r.Label, () => _vm.SelectedCoarseSearchRange, r => _vm.SelectedCoarseSearchRange = r));
        range.Children.Add(Gate(HintText(L.T("HalfDisc.SearchHint"), 0), () => _vm.IsBoundarySegmentStep));
        var rangeExpander = new Expander
        {
            Content = range,
            IsExpanded = false,
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        // WPF: the header is the small muted label, not a heading.
        var rangeHeader = new TextBlock { FontSize = 12, Foreground = Ui.Brush("TextFillColorTertiaryBrush") };
        rangeExpander.Header = rangeHeader;
        Live(() => rangeHeader.Text = _vm.SearchRangeHeader);
        panel.Children.Add(PageChrome.AutoScroll(rangeExpander));

        WrapPanel solve = Row(PageChrome.CommandButton(L.T("Xaml.SolveParameters"), _vm.SolveCommand, style: "AccentButtonStyle"),
            PageChrome.CommandButton(L.T("Xaml.CancelCalculation"), _vm.CancelCommand));
        solve.Margin = new Thickness(0, 0, 0, 10);
        panel.Children.Add(solve);
        ComboBox candidates = Combo(() => _vm.CoarseCandidates, c => c.Label, () => _vm.SelectedCoarseCandidate, c => _vm.SelectedCoarseCandidate = c);
        candidates.MaxDropDownHeight = 180;
        candidates.Margin = new Thickness(0, 0, 0, 8);
        ToolTipService.SetToolTip(candidates, L.T("Xaml.SelectACandidateToSeeItsPredictedCurvesOn"));
        panel.Children.Add(candidates);
        // Keep the full verdict and the next action beside the apply button.
        panel.Children.Add(LiveText(() => _vm.FitAssessment, hint: true, bottom: 10));
        CheckBox confirmed = Check(string.Empty, () => _vm.ContourConfirmed, v => _vm.ContourConfirmed = v);
        confirmed.Margin = new Thickness(0, 0, 0, 10);
        Live(() =>
        {
            ((TextBlock)confirmed.Content).Text = _vm.TraceConfirmationLabel;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(confirmed, _vm.TraceConfirmationLabel);
        });
        panel.Children.Add(confirmed);
        Button apply = Accent(string.Empty, _vm.ApplyParametersCommand, stretch: true);
        // A disabled button shows no tooltip in WinUI; the host carries the reason.
        var applyHost = new Border { Child = apply, Background = PageChrome.Transparent };
        Live(() =>
        {
            apply.Content = _vm.ApplyTraceLabel;
            ToolTipService.SetToolTip(applyHost, _vm.ApplyParametersHint);
        });
        panel.Children.Add(applyHost);
        return panel;
    }

    // ---- Responsive layout ----

    private void UpdateResponsiveLayout()
    {
        _narrowLayout = ActualWidth < NarrowBreakpoint;
        if (_narrowLayout)
        {
            _workArea.Height = double.NaN;
            _stageRow.Height = GridLength.Auto;
            _gapColumn.Width = new GridLength(0);
            _stepsColumn.Width = new GridLength(0);
            Grid.SetColumn(_stepsPanel, 0);
            Grid.SetRow(_stepsPanel, 1);
            _stepsPanel.Margin = new Thickness(0, 16, 0, 0);
            _stageCard.Height = StackedStageHeight;
            UpdateStepRows();
            return;
        }
        _stageRow.Height = new GridLength(1, GridUnitType.Star);
        _gapColumn.Width = new GridLength(16);
        _stepsColumn.Width = new GridLength(SidePanelWidth);
        Grid.SetColumn(_stepsPanel, 2);
        Grid.SetRow(_stepsPanel, 0);
        _stepsPanel.Margin = new Thickness(0);
        _stageCard.Height = double.NaN;
        double viewport = _workScroll.ActualHeight;
        double height = viewport > MinimumViewportForStretch ? viewport - 2 : double.NaN;
        if (!(double.IsNaN(height) && double.IsNaN(_workArea.Height)) && height != _workArea.Height) _workArea.Height = height;
        UpdateStepRows();
    }

    // The expanded step's row is the star: its card fills whatever the collapsed headers
    // leave over (its body scrolls if the content needs more). All collapsed, every row is
    // auto and the cards pile up at the top.
    private void UpdateStepRows()
    {
        if (_stepsPanel.RowDefinitions.Count < 3) return;
        bool stretch = !_narrowLayout;
        _stepsPanel.RowDefinitions[0].Height = RowHeight(stretch && _vm.StepOneExpanded);
        _stepsPanel.RowDefinitions[1].Height = RowHeight(stretch && _vm.StepTwoExpanded);
        _stepsPanel.RowDefinitions[2].Height = RowHeight(stretch && _vm.StepThreeExpanded);
    }

    private static GridLength RowHeight(bool expanded) => expanded
        ? new GridLength(1, GridUnitType.Star)
        : GridLength.Auto;
}
