using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI;

/// <summary>Main window: title bar, sidebar and the page host. The shell view model is the
/// WPF application's, created with the WPF dispatcher of this (the WinUI) UI thread.</summary>
internal sealed class StudioWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly AppSettingsStore _settingsStore;
    private readonly Grid _root = new();
    private readonly Border _pageHost = new();
    private readonly List<(Pages.Shell.SideNavItem Item, Workspace Workspace)> _nav = new();
    private AppSettings _settings;
    private readonly StudioDialogs _dialogs;
    private readonly Motion.ModalLayer _modal = new();
    private Pages.HomePage? _homePage;
    private const double SidebarWidth = 240;
    private Border _sidebarBorder = null!;
    private readonly Grid _sidebarGrid = new() { Margin = new Thickness(16, 0, 16, 0), Width = SidebarWidth - 33, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly StackPanel _topNav = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 16, 0, 0) };
    private readonly Button _backHome = new() { Width = 32, Height = 32, Padding = new Thickness(0), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _projectHeader = new() { Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(0) };
    private readonly TextBlock _projectName = new() { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _projectFamily = new() { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
    private readonly TextBlock _projectDirty = new() { FontSize = 11, Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Pages.Shell.ProjectSaveTrail _saveTrail = new();
    private Pages.Shell.SideNavItem _navSave = null!;
    private readonly Pages.Shell.DriveInfoCard _driveCard;
    private readonly Motion.ConnectedSurface _driveDetailsSurface = new();
    private readonly Border _driveDetailsDismiss = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed };
    private Grid _work = null!;
    private readonly System.Diagnostics.Stopwatch _sidebarWatch = new();
    private double _sidebarFrom, _sidebarTo, _sidebarDurationMs;
    private bool? _sidebarOpen;
    private int _sidebarVersion;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sidebarDone;
    private readonly Grid _contentRoot = new();
    private readonly Button _settingsButton = new();
    private readonly Border _settingsBackdrop = new();
    private readonly Motion.ConnectedSurface _settingsSurface = new();
    private Pages.SettingsPage? _settingsPage;
    private readonly Pages.ToastHost _toasts;
    private readonly Pages.JobDock _dock;
    private Pages.ExportPage? _exportPage;
    private Pages.PreviewPage? _previewPage;

    internal Pages.PreviewPage? PreviewPage => _previewPage;
    private Pages.BurnPage? _burnPage;
    private Pages.BurnPage? _calibrationBurnPage;
    private Pages.Calibration.CalibrationPage? _calibrationPage;

    internal Pages.Calibration.CalibrationPage? CalibrationPage => _calibrationPage;

    internal Pages.JobDock Dock => _dock;

    internal Pages.ExportPage? ExportPage => _exportPage;

    internal Pages.BurnPage? BurnPage => _burnPage;

    internal Pages.ToastHost Toasts => _toasts;

    internal Pages.SettingsPage? SettingsPage => _settingsPage;

    internal Motion.ConnectedSurface SettingsSurface => _settingsSurface;

    internal Pages.HomePage? HomePage => _homePage;

    internal ShellViewModel Shell => _shell;

    internal StudioWindow(AppSettings settings, AppSettingsStore settingsStore)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        Title = "Disc Image Studio";
        ExtendsContentIntoTitleBar = true;
        _shell = new ShellViewModel(System.Windows.Threading.Dispatcher.CurrentDispatcher, new WindowsImapiBurner(),
            Program.SmokeDirectory is null ? null : new SnapshotOpticalDriveProbe("none"));
        _shell.State.GenerationCanvasSize = settings.GenerationCanvasSize;
        _dialogs = new StudioDialogs();
        _shell.Dialogs = new FileDialogService(FileDialogOwner);
        _shell.ConfirmHandler = _dialogs.ConfirmAsync;
        _shell.SaveConfirmationHandler = _dialogs.ThreeWayAsync;
        _shell.ShowProjectDialogAsyncHandler = ShowProjectDialogAsync;
        PlaceWindow();
        AppWindow.Closing += OnAppWindowClosing;
        _messageHook = new WindowMessageHook(WinRT.Interop.WindowNative.GetWindowHandle(this), 0x5715, OnWindowMessage);

        // Title bar: the drag region, then the settings gear, then room for the caption
        // buttons. The gear sits outside the element given to SetTitleBar so it takes clicks.
        var titleRow = new Grid { Height = 32 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
        var dragArea = new Grid { Padding = new Thickness(12, 0, 0, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        // WPF TitleBar: the app icon, the app name, then the muted project title (name and
        // unsaved dot), trimmed with its full text as a tooltip, hidden without a project.
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLine.Children.Add(new Image
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DiscImageStudio-256.png"))),
        });
        titleLine.Children.Add(new TextBlock
        {
            Text = "Disc Image Studio",
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        });
        var projectTitle = new TextBlock
        {
            Margin = new Thickness(10, 0, 0, 0),
            MaxWidth = 420,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ui.Brush("TextFillColorTertiaryBrush"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        new Binder().On(_shell, () =>
        {
            projectTitle.Text = _shell.ProjectTitleDisplay;
            projectTitle.Visibility = string.IsNullOrEmpty(_shell.ProjectTitleDisplay) ? Visibility.Collapsed : Visibility.Visible;
            ToolTipService.SetToolTip(projectTitle, string.IsNullOrEmpty(_shell.ProjectTitleDisplay) ? null : _shell.ProjectTitleDisplay);
        }, nameof(ShellViewModel.ProjectTitleDisplay));
        titleLine.Children.Add(projectTitle);
        dragArea.Children.Add(titleLine);
        titleRow.Children.Add(dragArea);
        _settingsButton.Width = 46;
        _settingsButton.Height = 32;
        _settingsButton.Padding = new Thickness(0);
        _settingsButton.CornerRadius = new CornerRadius(0);
        _settingsButton.BorderThickness = new Thickness(0);
        _settingsButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _settingsButton.Content = Ui.Icon(MahApps.Metro.IconPacks.PackIconLucideKind.Settings, 16);
        ToolTipService.SetToolTip(_settingsButton, L.T("Xaml.OpenSettingsShortcut"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_settingsButton, L.T("Xaml.OpenSettingsShortcut"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_settingsButton, "Ctrl+,");
        _settingsButton.Click += (_, _) => _ = OpenSettingsAsync();
        Grid.SetColumn(_settingsButton, 1);
        titleRow.Children.Add(_settingsButton);
        SetTitleBar(dragArea);

        _driveCard = new Pages.Shell.DriveInfoCard(_shell.Drive);
        BuildSidebarChrome();
        BuildSidebar();
        var pane = NativePalette.Gradient(pane: true);
        _sidebarBorder = pane;
        pane.BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush");
        pane.BorderThickness = new Thickness(0, 0, 1, 0);
        pane.Width = SidebarWidth;
        pane.Visibility = Visibility.Collapsed;
        pane.Child = _sidebarGrid;
        pane.HorizontalAlignment = HorizontalAlignment.Left;
        Canvas.SetZIndex(pane, 1);

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var background = NativePalette.Gradient();
        Grid.SetRowSpan(background, 2);
        Grid.SetColumnSpan(background, 2);
        _root.Children.Add(background);
        Grid.SetColumnSpan(titleRow, 2);
        _root.Children.Add(titleRow);
        Grid.SetRow(_contentRoot, 1);
        Grid.SetColumnSpan(_contentRoot, 2);
        _contentRoot.Children.Add(pane);
        // Page host + the job dock: jobs report in the chrome instead of switching pages.
        var work = new Grid();
        _work = work;
        work.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        work.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        work.Children.Add(_pageHost);
        _dock = new Pages.JobDock(_shell);
        Grid.SetRow(_dock, 1);
        work.Children.Add(_dock);
        _contentRoot.Children.Add(work);
        _root.Children.Add(_contentRoot);

        // Settings: opens out of the title-bar gear and folds back into it over a dimmed
        // backdrop that keeps the page it came from visible (WPF: 320 ms open, 240 ms close).
        _settingsBackdrop.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0));
        _settingsBackdrop.Visibility = Visibility.Collapsed;
        _settingsBackdrop.Opacity = 0;
        Grid.SetRow(_settingsBackdrop, 1);
        Grid.SetColumnSpan(_settingsBackdrop, 2);
        _root.Children.Add(_settingsBackdrop);
        _settingsSurface.Backdrop = _settingsBackdrop;
        _settingsSurface.OpenDuration = TimeSpan.FromMilliseconds(320);
        _settingsSurface.CloseDuration = TimeSpan.FromMilliseconds(240);
        Grid.SetRow(_settingsSurface, 1);
        Grid.SetColumnSpan(_settingsSurface, 2);
        _root.Children.Add(_settingsSurface);

        _toasts = new Pages.ToastHost(_shell);
        Grid.SetRowSpan(_toasts, 2);
        Grid.SetColumnSpan(_toasts, 2);
        _root.Children.Add(_toasts);

        // Drive & disc details: a light-dismiss layer plus a surface that grows out of the
        // sidebar drive card and folds back into it.
        Grid.SetRow(_driveDetailsDismiss, 1);
        Grid.SetColumnSpan(_driveDetailsDismiss, 2);
        _driveDetailsDismiss.PointerPressed += (_, e) =>
        {
            _shell.Drive.IsDetailsOpen = false;
            e.Handled = true;
        };
        _root.Children.Add(_driveDetailsDismiss);
        _driveDetailsSurface.Content = new Pages.Shell.DriveDetailsPanel(_shell.Drive);
        _driveDetailsSurface.HorizontalAlignment = HorizontalAlignment.Left;
        _driveDetailsSurface.VerticalAlignment = VerticalAlignment.Bottom;
        _driveDetailsSurface.Margin = new Thickness(SidebarWidth + 8, 0, 0, 16);
        _driveDetailsSurface.OpenDuration = TimeSpan.FromMilliseconds(260);
        _driveDetailsSurface.CloseDuration = TimeSpan.FromMilliseconds(200);
        Grid.SetRow(_driveDetailsSurface, 1);
        Grid.SetColumnSpan(_driveDetailsSurface, 2);
        _root.Children.Add(_driveDetailsSurface);

        Grid.SetRowSpan(_modal, 2);
        Grid.SetColumnSpan(_modal, 2);
        _root.Children.Add(_modal);
        // Confirmations sit above everything, in-window cards included (WPF BurnConfirmModal).
        Grid.SetRowSpan((FrameworkElement)_dialogs.Layer, 2);
        Grid.SetColumnSpan((FrameworkElement)_dialogs.Layer, 2);
        _root.Children.Add(_dialogs.Layer);
        // WPF stacking: drive details 14/15, toasts 20, settings 24/25, then the modal cards.
        Canvas.SetZIndex(_driveDetailsDismiss, 14);
        Canvas.SetZIndex(_driveDetailsSurface, 15);
        Canvas.SetZIndex(_toasts, 20);
        Canvas.SetZIndex(_settingsBackdrop, 24);
        Canvas.SetZIndex(_settingsSurface, 25);
        Canvas.SetZIndex(_modal, 30);
        Canvas.SetZIndex(_dialogs.Layer, 40);
        Content = _root;
        ApplyTheme(_settings.Theme);

        _shell.PropertyChanged += OnShellChanged;
        _shell.Drive.PropertyChanged += OnDriveChanged;
        _shell.ProjectSaved += PlayProjectSaveTrail;
        _navSave.IsEnabled = _shell.SaveProjectCommand.CanExecute(null);
        _shell.SaveProjectCommand.CanExecuteChanged += (_, _) => _navSave.IsEnabled = _shell.SaveProjectCommand.CanExecute(null);
        _root.PreviewKeyDown += OnPreviewKeyDown;
        L.LanguageChanged += OnLanguageChanged;
        ShowPage(_shell.CurrentWorkspace);
        UpdateDockVisibility();
        UpdateProjectHeader();
        _root.Loaded += (_, _) =>
        {
            DesktopStartupLog.WindowLoaded();
            _shell.MarkWindowLoaded();
            _shell.Drive.Start();
        };
        Closed += (_, _) =>
        {
            L.LanguageChanged -= OnLanguageChanged;
            _messageHook?.Dispose();
            _dialogs.CancelPending();
            _shell.Drive.OnWindowClosed();
            _shell.LivePreview.OnWindowClosed();
            _shell.Design.OnWindowClosed();
            _shell.Calibration.OnWindowClosed();
        };
    }

    /// <summary>The WPF sidebar's fixed parts: the project header (back-home button, name with
    /// family badge and unsaved mark, the save trail over it) and the drive card at the bottom.
    /// Built once; the labelled entries are rebuilt on a language switch.</summary>
    private void BuildSidebarChrome()
    {
        _sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sidebarGrid.Children.Add(_topNav);
        _driveCard.Margin = new Thickness(0, 0, 0, 16);
        _driveCard.Visibility = Visibility.Collapsed;
        Grid.SetRow(_driveCard, 1);
        _sidebarGrid.Children.Add(_driveCard);

        _backHome.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _backHome.Content = Ui.Icon(MahApps.Metro.IconPacks.PackIconLucideKind.ChevronLeft, 17, Ui.Brush("TextFillColorSecondaryBrush"));
        _backHome.Click += (_, _) => { if (_shell.BackHomeCommand.CanExecute(null)) _shell.BackHomeCommand.Execute(null); };
        _projectHeader.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _projectHeader.Click += (_, _) => _ = _shell.EditProjectCommand.ExecuteAsync(null);
        var headerText = new StackPanel();
        headerText.Children.Add(_projectName);
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        meta.Children.Add(new Border { Padding = new Thickness(5, 1, 5, 1), CornerRadius = new CornerRadius(2), Background = Ui.Brush("ControlFillColorTertiaryBrush"), Child = _projectFamily });
        _projectFamily.Foreground = Ui.Brush("TextFillColorSecondaryBrush");
        _projectDirty.Foreground = Ui.Brush("SystemFillColorCautionBrush");
        _projectDirty.VerticalAlignment = VerticalAlignment.Center;
        meta.Children.Add(_projectDirty);
        headerText.Children.Add(meta);
        _projectHeader.Content = headerText;
        var headerHost = new Grid { Margin = new Thickness(8, 0, 0, 0) };
        headerHost.Children.Add(_projectHeader);
        // Saved acknowledgement: one solid line segment runs a single lap around the header.
        headerHost.Children.Add(_saveTrail);
        var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(_backHome);
        Grid.SetColumn(headerHost, 1);
        header.Children.Add(headerHost);
        _topNav.Children.Add(header);
    }

    /// <summary>The WPF sidebar entries in their order: Save, then the disc-making group
    /// (design, export, burn) and the calibration group (preview, calibration).</summary>
    private void BuildSidebar()
    {
        while (_topNav.Children.Count > 1) _topNav.Children.RemoveAt(1);
        _nav.Clear();
        string back = L.T("Xaml.BackToHome");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_backHome, back);
        ToolTipService.SetToolTip(_backHome, back);
        ToolTipService.SetToolTip(_projectHeader, L.T("Xaml.ProjectSettings"));
        _projectDirty.Text = L.T("Xaml.Unsaved");
        bool saveEnabled = _navSave?.IsEnabled ?? true;
        _navSave = new Pages.Shell.SideNavItem(MahApps.Metro.IconPacks.PackIconLucideKind.Save, L.T("Xaml.Save")) { IsEnabled = saveEnabled };
        _navSave.Activated += () => { if (_shell.SaveProjectCommand.CanExecute(null)) _shell.SaveProjectCommand.Execute(null); };
        _topNav.Children.Add(_navSave);
        _topNav.Children.Add(Group(L.T("Xaml.GroupDiscMaking"), 6));
        _topNav.Children.Add(NavItem(MahApps.Metro.IconPacks.PackIconLucideKind.Palette, L.T("Xaml.Design"), Workspace.Design));
        _topNav.Children.Add(NavItem(MahApps.Metro.IconPacks.PackIconLucideKind.FileDown, L.T("Xaml.Export"), Workspace.Export));
        _topNav.Children.Add(NavItem(MahApps.Metro.IconPacks.PackIconLucideKind.Flame, L.T("Xaml.Burn"), Workspace.Burn));
        _topNav.Children.Add(Group(L.T("Xaml.GroupCalibration"), 14));
        _topNav.Children.Add(NavItem(MahApps.Metro.IconPacks.PackIconLucideKind.Eye, L.T("Xaml.Preview"), Workspace.Preview));
        _topNav.Children.Add(NavItem(MahApps.Metro.IconPacks.PackIconLucideKind.Crosshair, L.T("Xaml.Calibration"), Workspace.Calibration));
        UpdateNavActive();
    }

    /// <summary>The UI is built in code, so a language switch rebuilds the chrome and the pages
    /// (the WPF window re-reads its bindings); view-model text is refreshed by the shell.</summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        var view = _designPage?.Surface.View;
        _shell.Relocalize();
        BuildSidebar();
        _homePage = null;
        _designPage = null;
        _exportPage = null;
        _previewPage = null;
        _burnPage = null;
        _calibrationBurnPage = null;
        _calibrationPage = null;
        _pageHost.Child = null;
        if (view is { } previous)
        {
            _designPage = new Pages.Design.DesignPage(_shell.Design);
            _designPage.Surface.View = previous;
        }
        ShowPage(_shell.CurrentWorkspace);
    }

    private void ApplyTheme(AppTheme theme)
        => _root.RequestedTheme = theme switch
        {
            AppTheme.Dark => ElementTheme.Dark,
            AppTheme.Light => ElementTheme.Light,
            _ => ElementTheme.Default,
        };

    private static TextBlock Group(string text, double top) => new()
    {
        Text = text,
        FontSize = 11,
        Margin = new Thickness(12, top, 0, 4),
        Foreground = Ui.Brush("TextFillColorTertiaryBrush"),
    };

    private Pages.Shell.SideNavItem NavItem(MahApps.Metro.IconPacks.PackIconLucideKind icon, string text, Workspace workspace)
    {
        var item = new Pages.Shell.SideNavItem(icon, text);
        item.Activated += () => _shell.NavigateTo(workspace);
        _nav.Add((item, workspace));
        return item;
    }

    private void UpdateNavActive()
    {
        Workspace active = _shell.CurrentWorkspace == Workspace.CalibrationBurn ? Workspace.Calibration : _shell.CurrentWorkspace;
        foreach ((Pages.Shell.SideNavItem item, Workspace workspace) in _nav) item.IsActive = workspace == active;
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.CurrentWorkspace)) ShowPage(_shell.CurrentWorkspace);
        if (e.PropertyName is nameof(ShellViewModel.CurrentWorkspace) or nameof(ShellViewModel.IsProjectOpen)
            or nameof(ShellViewModel.IsDirty) or nameof(ShellViewModel.CurrentProject))
        {
            UpdateNavActive();
            UpdateProjectHeader();
        }
        if (e.PropertyName is nameof(ShellViewModel.IsJobDockVisible) or nameof(ShellViewModel.CurrentWorkspace) or nameof(ShellViewModel.IsJobRunning))
            UpdateDockVisibility();
    }

    // ---- Sidebar (WPF MainWindow: SetSidebarOpen, UpdateProjectHeader, drive card) ----

    private void UpdateProjectHeader()
    {
        SetSidebarOpen(_shell.IsProjectMode);
        UpdateDriveCardVisibility();
        if (!_shell.IsProjectOpen) return;
        _projectName.Text = _shell.CurrentProject!.Name;
        _projectFamily.Text = _shell.CurrentProject.FamilyLabel;
        _projectDirty.Visibility = _shell.IsDirty ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The project sidebar slides in from the window edge when a project opens and back
    /// out when returning home, pushing the page column with it (WPF: 260 ms in, 200 ms out,
    /// scaled by the distance left, at least 90 ms; a reversal starts from the position on
    /// screen). The layout changes once, at the start; the slide itself is a composition
    /// animation of the sidebar's and the page column's translation, so it keeps its frame rate
    /// while the UI thread is busy loading the project that opened it.</summary>
    private void SetSidebarOpen(bool open)
    {
        if (_sidebarOpen == open) return;
        bool first = _sidebarOpen is null;
        _sidebarOpen = open;
        _sidebarBorder.IsHitTestVisible = open;
        int version = ++_sidebarVersion;
        _sidebarDone?.Stop();
        _sidebarDone = null;
        double from = SidebarProgress();
        double to = open ? 1 : 0;
        _sidebarBorder.Visibility = Visibility.Visible;
        _work.Margin = new Thickness(open ? SidebarWidth : 0, 0, 0, 0);
        if (first || !Motion.StudioTiming.Enabled || Math.Abs(from - to) < 0.002)
        {
            _sidebarWatch.Reset();
            _sidebarFrom = _sidebarTo = to;
            Slide(_sidebarBorder, null, -SidebarWidth * (1 - to), 0, null);
            Slide(_work, null, 0, 0, null);
            _sidebarBorder.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        double duration = Math.Max(90, (open ? 260 : 200) * Math.Abs(to - from));
        _sidebarFrom = from;
        _sidebarTo = to;
        _sidebarDurationMs = duration;
        _sidebarWatch.Restart();
        var compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_sidebarBorder).Compositor;
        // Motion.EaseOut (cubic) in, Motion.EaseIn (quadratic) out.
        var ease = open
            ? compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.33f, 1f), new System.Numerics.Vector2(0.68f, 1f))
            : compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.11f, 0f), new System.Numerics.Vector2(0.5f, 0f));
        // The page column's layout position is already final; its translation starts where
        // the sidebar's right edge is on screen and settles at zero.
        double layoutLeft = open ? SidebarWidth : 0;
        Slide(_sidebarBorder, compositor, -SidebarWidth * (1 - from), -SidebarWidth * (1 - to), ease, duration);
        Slide(_work, compositor, SidebarWidth * from - layoutLeft, SidebarWidth * to - layoutLeft, ease, duration);
        // Keep the callback alive when loading a page or switching languages triggers a GC.
        var done = _sidebarDone = DispatcherQueue.CreateTimer();
        done.Interval = TimeSpan.FromMilliseconds(duration + 20);
        done.IsRepeating = false;
        done.Tick += (_, _) =>
        {
            if (version != _sidebarVersion) return;
            _sidebarDone = null;
            _sidebarWatch.Reset();
            _sidebarFrom = _sidebarTo;
            if (!open) _sidebarBorder.Visibility = Visibility.Collapsed;
        };
        done.Start();
    }

    /// <summary>0 = closed, 1 = open, as on screen now (an approximation of the composition
    /// curve, used only to start a reversal from where the sidebar is).</summary>
    private double SidebarProgress()
    {
        if (!_sidebarWatch.IsRunning) return _sidebarTo;
        double t = Math.Clamp(_sidebarWatch.Elapsed.TotalMilliseconds / _sidebarDurationMs, 0, 1);
        double eased = _sidebarTo > _sidebarFrom ? Motion.StudioTiming.EaseOut(t) : Motion.StudioTiming.EaseIn(t);
        return Motion.StudioTiming.Lerp(_sidebarFrom, _sidebarTo, eased);
    }

    private static void Slide(UIElement element, Microsoft.UI.Composition.Compositor? compositor, double from, double to,
        Microsoft.UI.Composition.CompositionEasingFunction? ease, double durationMs = 0)
    {
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
        if (compositor is null || ease is null)
        {
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3((float)to, 0, 0));
            return;
        }
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0f, new System.Numerics.Vector3((float)from, 0, 0));
        animation.InsertKeyFrame(1f, new System.Numerics.Vector3((float)to, 0, 0), ease);
        animation.Duration = TimeSpan.FromMilliseconds(durationMs);
        visual.StartAnimation("Translation", animation);
    }

    internal bool SidebarHidden => _sidebarOpen == false && !_sidebarWatch.IsRunning && _sidebarBorder.Visibility == Visibility.Collapsed;
    internal bool SidebarShown => _sidebarOpen == true && !_sidebarWatch.IsRunning && _sidebarBorder.Visibility == Visibility.Visible && _work.Margin.Left == SidebarWidth;

    internal Pages.Shell.SideNavItem SaveItem => _navSave;

    internal Pages.Shell.ProjectSaveTrail SaveTrail => _saveTrail;

    /// <summary>A successful save acknowledges on the project header itself; if the header is
    /// not on screen the lap is simply skipped.</summary>
    private void PlayProjectSaveTrail()
    {
        if (!_shell.IsProjectOpen || _sidebarBorder.Visibility != Visibility.Visible) return;
        _saveTrail.Play();
    }

    /// <summary>The drive module is a project-mode surface: hidden before a project opens and
    /// when no recorder is present.</summary>
    private void UpdateDriveCardVisibility()
    {
        bool visible = _shell.IsProjectMode && _shell.Drive.HasDrive;
        _driveCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) _shell.Drive.IsDetailsOpen = false;
        SyncDriveDetails();
    }

    private void OnDriveChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpticalDriveViewModel.HasDrive)) UpdateDriveCardVisibility();
        if (e.PropertyName == nameof(OpticalDriveViewModel.IsDetailsOpen)) SyncDriveDetails();
    }

    private void SyncDriveDetails()
    {
        bool open = _shell.Drive.IsDetailsOpen && _driveCard.Visibility == Visibility.Visible;
        if (open == _driveDetailsSurface.IsOpen) return;
        if (open)
        {
            _driveDetailsDismiss.Visibility = Visibility.Visible;
            _driveDetailsSurface.Open(() => _driveCard.Anchor);
        }
        else
        {
            _driveDetailsDismiss.Visibility = Visibility.Collapsed;
            _driveDetailsSurface.Close();
        }
    }

    // ---- Keyboard (WPF MainWindow_PreviewKeyDown) ----

    private static bool IsDown(Windows.System.VirtualKey key)
        => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        bool control = IsDown(Windows.System.VirtualKey.Control);
        bool shift = IsDown(Windows.System.VirtualKey.Shift);
        bool alt = IsDown(Windows.System.VirtualKey.Menu);
        bool controlOnly = control && !shift && !alt;
        Windows.System.VirtualKey key = e.Key;
        const Windows.System.VirtualKey Comma = (Windows.System.VirtualKey)188;
        // A confirmation owns the keyboard; its own layer handles Escape and Tab.
        if (_dialogs.IsOpen) return;
        if (_settingsPage is { IsActiveSession: true } settings)
        {
            // Settings own the keyboard: Escape and Ctrl+, leave it wherever focus is; workspace
            // shortcuts must not act on the page hidden underneath.
            if (key == Windows.System.VirtualKey.Escape && !_modal.IsOpen)
            {
                e.Handled = true;
                settings.RequestClose();
            }
            else if (key == Comma && controlOnly)
            {
                e.Handled = true;
                settings.RequestClose();
            }
            else if (controlOnly && key is not (Windows.System.VirtualKey.C or Windows.System.VirtualKey.V
                or Windows.System.VirtualKey.X or Windows.System.VirtualKey.A or Windows.System.VirtualKey.Z))
            {
                e.Handled = true;
            }
            return;
        }
        if (key == Windows.System.VirtualKey.Escape && _shell.Drive.IsDetailsOpen && !_modal.IsOpen)
        {
            e.Handled = true;
            _shell.Drive.IsDetailsOpen = false;
            _driveCard.Anchor.Focus(FocusState.Keyboard);
            return;
        }
        // A modal card owns the keyboard surface; no save/settings shortcuts behind it.
        if (_modal.IsOpen) return;
        if (key == Comma && controlOnly)
        {
            e.Handled = true;
            _ = OpenSettingsAsync();
            return;
        }
        // Ctrl+1..5 switch workspaces in sidebar order (design, export, burn, preview, calibration).
        if (controlOnly)
        {
            Workspace? target = key switch
            {
                Windows.System.VirtualKey.Number1 or Windows.System.VirtualKey.NumberPad1 => Workspace.Design,
                Windows.System.VirtualKey.Number2 or Windows.System.VirtualKey.NumberPad2 => Workspace.Export,
                Windows.System.VirtualKey.Number3 or Windows.System.VirtualKey.NumberPad3 => Workspace.Burn,
                Windows.System.VirtualKey.Number4 or Windows.System.VirtualKey.NumberPad4 => Workspace.Preview,
                Windows.System.VirtualKey.Number5 or Windows.System.VirtualKey.NumberPad5 => Workspace.Calibration,
                _ => null,
            };
            if (target is { } workspace)
            {
                e.Handled = true;
                _shell.NavigateTo(workspace);
                return;
            }
        }
        if (key == Windows.System.VirtualKey.S && control && !alt)
        {
            if (_shell.CurrentWorkspace is Workspace.Calibration or Workspace.CalibrationBurn)
            {
                e.Handled = true;
                if (_shell.Calibration.SaveSessionCommand.CanExecute(null)) _shell.Calibration.SaveSessionCommand.Execute(null);
            }
            else if (_shell.IsProjectOpen)
            {
                e.Handled = true;
                _ = shift ? _shell.SaveProjectAsCommand.ExecuteAsync(null) : _shell.SaveProjectCommand.ExecuteAsync(null);
            }
        }
    }

    private void UpdateDockVisibility()
        => _dock.Visibility = _shell.IsJobDockVisible ? Visibility.Visible : Visibility.Collapsed;

    internal Workspace ShownWorkspace { get; private set; }

    private Pages.Design.DesignPage? _designPage;

    internal Pages.Design.DesignPage? DesignPage => _designPage;

    private void ShowPage(Workspace workspace)
    {
        ShownWorkspace = workspace;
        UIElement page = workspace switch
        {
            Workspace.Home => _homePage ??= new Pages.HomePage(_shell.Home),
            Workspace.Design => _designPage ??= new Pages.Design.DesignPage(_shell.Design),
            Workspace.Preview => _previewPage ??= new Pages.PreviewPage(_shell.LivePreview),
            Workspace.Export => _exportPage ??= new Pages.ExportPage(_shell.Export),
            Workspace.Burn => _burnPage ??= new Pages.BurnPage(_shell.Burn, _shell),
            Workspace.CalibrationBurn => _calibrationBurnPage ??= new Pages.BurnPage(_shell.CalibrationBurn, _shell),
            Workspace.Calibration => _calibrationPage ??= new Pages.Calibration.CalibrationPage(
                _shell.Calibration, _shell, SaveAsPresetCommand),
            _ => throw new ArgumentOutOfRangeException(nameof(workspace)),
        };
        if (_pageHost.Child == page) return;
        _pageHost.Child = page;
        ResetPageScroll(page);
        Motion.StudioMotion.Enter(page);
    }

    /// <summary>WPF ResetPageScroll: a page shown again starts at its top-left.</summary>
    private static void ResetPageScroll(DependencyObject root)
    {
        if (root is ScrollViewer scroller) scroller.ChangeView(0, 0, null, true);
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++) ResetPageScroll(VisualTreeHelper.GetChild(root, index));
    }

    internal Motion.ModalLayer Modal => _modal;

    internal StudioDialogs Dialogs => _dialogs;

    /// <summary>The WPF MainWindow.ShowProjectDialog: the same view model, prefilled the same
    /// way for project settings, shown as a modal card.</summary>
    private Task<ProjectDialogResult?> ShowProjectDialogAsync(ProjectDialogRequest request)
    {
        ProjectDialogViewModel viewModel = new(
            _shell.State,
            request,
            new RecentTemplateStore(),
            _settings.DefaultProjectDirectory);
        if (request.EditMode && _shell.CurrentProject is { } project)
        {
            // Prefill from State so calibration-updated geometry shows its live values.
            viewModel.Family = project.Family;
            viewModel.Name = project.Name;
            if (project.Family == OpticalDiscFamily.Dvd)
            {
                viewModel.InnerRadiusText = _shell.State.DvdInnerRadius;
                viewModel.OuterRadiusText = _shell.State.DvdOuterRadius;
                viewModel.SectorsText = _shell.State.DvdTotalSectors;
                viewModel.UsableSectorsText = _shell.State.DvdUsableSectors;
                viewModel.PitchLinearText = _shell.State.DvdPitchLinear;
                viewModel.PitchQuadraticText = _shell.State.DvdPitchQuadratic;
                viewModel.PitchCubicText = _shell.State.DvdPitchCubic;
            }
            else if (project.Family == OpticalDiscFamily.BluRay)
            {
                viewModel.InnerRadiusText = _shell.State.BdInnerRadius;
                viewModel.OuterRadiusText = _shell.State.BdOuterRadius;
                viewModel.SectorsText = _shell.State.BdTotalSectors;
                viewModel.UsableSectorsText = _shell.State.BdUsableSectors;
                viewModel.PitchLinearText = _shell.State.BdPitchLinear;
                viewModel.PitchQuadraticText = _shell.State.BdPitchQuadratic;
                viewModel.PitchCubicText = _shell.State.BdPitchCubic;
            }
            else
            {
                viewModel.InnerRadiusText = _shell.State.CdInnerRadius;
                viewModel.OuterRadiusText = _shell.State.CdOuterRadius;
                viewModel.SectorsText = _shell.State.CdSectors;
                viewModel.UsableSectorsText = _shell.State.CdUsableSectors;
                viewModel.PitchLinearText = _shell.State.CdPitchLinear;
                viewModel.PitchQuadraticText = _shell.State.CdPitchQuadratic;
                viewModel.PitchCubicText = _shell.State.CdPitchCubic;
            }
        }

        var access = new Pages.StudioDialogsAccess(PickDirectory, _dialogs.ConfirmAsync);
        return Pages.ProjectDialog.ShowAsync(viewModel, _modal, access);
    }

    private string? PickDirectory(string initialDirectory)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = L.T("选择工程保存位置"),
            InitialDirectory = initialDirectory,
        };
        return dialog.ShowDialog(FileDialogOwner()) == true ? dialog.FolderName : null;
    }

    private System.Windows.Window? _fileDialogOwner;

    internal System.Windows.Window FileDialogOwner()
        => _fileDialogOwner ??= StudioDialogs.CreateFileDialogOwner(WinRT.Interop.WindowNative.GetWindowHandle(this));

    // ---- Settings (title bar gear) ----

    /// <summary>Settings expand from the gear and return to it on close. Saving applies
    /// language, resolution and cache location. Theme changes take effect at restart.</summary>
    internal async Task OpenSettingsAsync()
    {
        if (_modal.IsOpen) return;
        if (_settingsPage is { IsActiveSession: true } open)
        {
            open.RequestClose();
            return;
        }
        var viewModel = new SettingsViewModel(_settings, _settingsStore) { IsBusyProvider = () => _shell.IsBusy };
        PropertyChangedEventHandler busyHandler = (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.IsBusy)) viewModel.RefreshBusyState();
        };
        _shell.PropertyChanged += busyHandler;
        viewModel.RefreshBusyState();
        var page = new Pages.SettingsPage(viewModel, _dialogs, PickFolder);
        _settingsPage = page;
        _settingsSurface.Content = page;
        // The drive details fold away first. Tab stays inside the page (its TabFocusNavigation
        // is Cycle), so the page behind is out of reach by keyboard as well as by pointer.
        _shell.Drive.IsDetailsOpen = false;
        _settingsSurface.Open(() => _settingsButton);
        _contentRoot.IsHitTestVisible = false;
        page.Loaded += (_, _) => page.FocusFirst();
        Pages.SettingsOutcome outcome;
        try
        {
            outcome = await page.Completion;
        }
        finally
        {
            _shell.PropertyChanged -= busyHandler;
        }
        if (ReferenceEquals(_settingsPage, page))
        {
            _settingsSurface.Close();
            _contentRoot.IsHitTestVisible = true;
            _settingsButton.Focus(FocusState.Programmatic);
        }
        if (outcome is Pages.SettingsOutcome.Saved && viewModel.SavedSettings is { } saved)
            ApplySettings(saved);
    }

    private void ApplySettings(AppSettings settings)
    {
        bool languageChanged = _settings.Language != settings.Language;
        bool themeChanged = _settings.Theme != settings.Theme;
        _settings = settings;
        _shell.State.GenerationCanvasSize = settings.GenerationCanvasSize;
        // The theme is the application's, fixed at start-up (see StudioApplication): switching
        // only the window would mix the two themes' colours, so a new theme waits for a restart.
        if (themeChanged) _shell.ShowToast(L.T("主题"), L.T("重启应用后生效。"), ToastKind.Info);
        if (languageChanged) L.SetLanguage(settings.Language);
        string cacheDirectory = TempFiles.TryConfigureCacheDirectory(settings.CacheDirectory);
        if (settings.CacheDirectory.Length > 0
            && !string.Equals(cacheDirectory, settings.CacheDirectory, StringComparison.OrdinalIgnoreCase))
        {
            _shell.ShowToast(L.T("缓存位置不可用"), L.T("已改用默认缓存目录。"), ToastKind.Warning);
        }
        if (languageChanged) _shell.ShowToast(L.T("语言设置已保存"), L.T("界面文字已立即更新。"), ToastKind.Info);
    }

    private string? PickFolder(string title, string? initialDirectory)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        string start = string.IsNullOrWhiteSpace(initialDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : initialDirectory;
        if (Directory.Exists(start)) dialog.InitialDirectory = start;
        return dialog.ShowDialog(FileDialogOwner()) == true ? dialog.FolderName : null;
    }

    // ---- Calibration: save as preset (WPF PresetSaveWindow) ----

    private CommunityToolkit.Mvvm.Input.AsyncRelayCommand? _saveAsPreset;

    /// <summary>The calibration page's "保存为预设": the view model's own command, whose name
    /// prompt (a synchronous WPF dialog) is answered by the preset card. The first run only
    /// reaches the prompt when the setup parses, exactly as before the WPF dialog opened; the
    /// second run saves under the confirmed name.</summary>
    internal CommunityToolkit.Mvvm.Input.AsyncRelayCommand SaveAsPresetCommand
    {
        get
        {
            if (_saveAsPreset is null)
            {
                CommunityToolkit.Mvvm.Input.RelayCommand inner = _shell.Calibration.SaveAsPresetCommand;
                _saveAsPreset = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(SaveAsPresetAsync, () => inner.CanExecute(null));
                inner.CanExecuteChanged += (_, _) => _saveAsPreset.NotifyCanExecuteChanged();
            }
            return _saveAsPreset;
        }
    }

    private async Task SaveAsPresetAsync()
    {
        if (_modal.IsOpen) return;
        CalibrationViewModel calibration = _shell.Calibration;
        bool asked = false;
        calibration.ShowPresetSaveDialog = () => { asked = true; return null; };
        try { calibration.SaveAsPresetCommand.Execute(null); }
        finally { calibration.ShowPresetSaveDialog = null; }
        if (!asked) return;
        string? name = await Pages.PresetSaveCard.ShowAsync(_modal);
        if (name is null) return;
        calibration.ShowPresetSaveDialog = () => new PresetSaveResult(name);
        try { calibration.SaveAsPresetCommand.Execute(null); }
        finally { calibration.ShowPresetSaveDialog = null; }
    }

    // ---- Window frame, closing and faults (WPF MainWindow / WindowWorkArea / AppHost) ----

    private const double PreferredWidth = 1180, PreferredHeight = 720, MinimumWidth = 720, MinimumHeight = 560;
    private readonly WindowMessageHook? _messageHook;
    private bool _closeApproved;
    private bool _isCloseFlowRunning;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);

    private double DpiScale
    {
        get
        {
            uint dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            return dpi == 0 ? 1 : dpi / 96.0;
        }
    }

    /// <summary>The WPF window's 1180 × 720 at the centre of the screen, clamped to the work area.</summary>
    private void PlaceWindow()
    {
        double scale = DpiScale;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        int width = (int)Math.Min(area.Width, Math.Round(PreferredWidth * scale));
        int height = (int)Math.Min(area.Height, Math.Round(PreferredHeight * scale));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }

    private IntPtr? OnWindowMessage(uint message, IntPtr wParam, IntPtr lParam)
    {
        const uint WmGetMinMaxInfo = 0x0024, WmQueryEndSession = 0x0011;
        if (message == WmGetMinMaxInfo && lParam != IntPtr.Zero)
        {
            // MinWidth 720 / MinHeight 560 (DIPs) as the WPF window; ptMinTrackSize is at 24.
            double scale = DpiScale;
            System.Runtime.InteropServices.Marshal.WriteInt32(lParam, 24, (int)Math.Ceiling(MinimumWidth * scale));
            System.Runtime.InteropServices.Marshal.WriteInt32(lParam, 28, (int)Math.Ceiling(MinimumHeight * scale));
            return null;
        }
        if (message == WmQueryEndSession && _shell.IsProjectOpen && _shell.IsDirty && !_isCloseFlowRunning && !_closeApproved)
        {
            // Windows shutdown and logoff do not raise Closing, so the same unsaved-changes gate
            // runs here: the session end is refused while the save card resolves; saving or
            // discarding then closes the window normally.
            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShutdownBlockReasonCreate(hwnd, L.T("有未保存的更改"));
            DispatcherQueue.TryEnqueue(async () =>
            {
                try { await RunCloseFlowAsync(); }
                finally { ShutdownBlockReasonDestroy(hwnd); }
            });
            return IntPtr.Zero;
        }
        return null;
    }

    /// <summary>The WPF MainWindow_Closing: open settings leave first (with their own unsaved
    /// prompt); a dirty project asks save / discard / cancel before the window may close.</summary>
    private void OnAppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_closeApproved) return;
        if (_settingsPage is { IsActiveSession: true } settings)
        {
            args.Cancel = true;
            settings.RequestClose();
            return;
        }
        if (!_shell.IsProjectOpen || !_shell.IsDirty) return;
        // Veto first, synchronously; the save card is awaited afterwards.
        args.Cancel = true;
        if (_isCloseFlowRunning) return;
        _ = RunCloseFlowAsync();
    }

    private async Task RunCloseFlowAsync()
    {
        if (_isCloseFlowRunning) return;
        _isCloseFlowRunning = true;
        try
        {
            CancelEventArgs decision = new();
            try { await _shell.HandleWindowClosingAsync(decision); }
            catch (InvalidOperationException)
            {
                // Another modal already owns the dialog surface; keep the window open.
                return;
            }
            // Cancelled by the user, or the save failed and nothing may be lost.
            if (decision.Cancel) return;
        }
        finally
        {
            _isCloseFlowRunning = false;
        }
        _closeApproved = true;
        Close();
    }

    /// <summary>The WPF last-resort fault report: details land in the job log and an error
    /// toast, so a fault neither disappears silently nor ends the process.</summary>
    internal void ReportUnhandledFault(Exception exception)
    {
        _shell.AppendLog($"[{DateTime.Now:HH:mm:ss}] " + L.T("发生未处理的异常：") + L.Error(exception) + "\n"
            + exception.StackTrace + "\n");
        _shell.ShowToast(L.T("发生内部错误"), L.Error(exception), ToastKind.Error);
    }

    internal Task RunSmokeAsync(string directory) => Validation.NativeSmoke.RunAsync(this, directory);
}
