using System;
using System.Threading.Tasks;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Motion;
using DiscImageStudio.WinUI.Services;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Pages;

internal enum SettingsOutcome
{
    Cancelled,
    Saved,
}

/// <summary>
/// The settings surface shares the application's General, Storage and About view models.
/// Back, Cancel and Escape offer to save or discard outstanding edits.
/// </summary>
internal sealed class SettingsPage : UserControl
{
    private readonly SettingsViewModel _vm;
    private readonly StudioDialogs _dialogs;
    private readonly Binder _bind = new();
    private readonly Shell.SideNavItem[] _nav = new Shell.SideNavItem[3];
    private readonly UIElement[] _panels = new UIElement[3];
    private readonly ScrollViewer _scroller = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly StackPanel _column = new();
    private readonly TaskCompletionSource<SettingsOutcome> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _category = -1;
    private bool _isCloseFlowRunning;

    internal SettingsPage(SettingsViewModel vm, StudioDialogs dialogs, Func<string, string?, string?> pickFolder)
    {
        _vm = vm;
        _dialogs = dialogs;
        vm.PickDirectory = pickFolder;
        vm.ConfirmClearCache = () => dialogs.ConfirmAsync(
            L.T("清空缓存"),
            L.T("将删除本应用写入缓存目录的缩略图、合成图与预览图片。工程文件与导出文件不受影响。"),
            L.T("清空缓存"));

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 12, 24, 8) };
        var back = new Button { Width = 40, Height = 40, Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Content = Ui.Icon(PackIconLucideKind.ArrowLeft, 18) };
        ToolTipService.SetToolTip(back, L.T("Settings.Cancel"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(back, L.T("Xaml.BackToHome"));
        back.Click += (_, _) => RequestClose();
        header.Children.Add(back);
        TextBlock title = Ui.Label(L.T("Settings.Settings"), "TitleTextBlockStyle");
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(12, 0, 0, 2);
        header.Children.Add(title);
        root.Children.Add(header);

        var body = new Grid();
        Grid.SetRow(body, 1);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nav = new StackPanel { Margin = new Thickness(12, 8, 12, 12), Spacing = 2 };
        (string Label, PackIconLucideKind Icon)[] categories =
        [
            (L.T("Settings.General"), PackIconLucideKind.SlidersHorizontal),
            (L.T("Settings.Storage"), PackIconLucideKind.HardDrive),
            (L.T("Xaml.About"), PackIconLucideKind.Info),
        ];
        for (int index = 0; index < categories.Length; index++)
        {
            int category = index;
            // The sidebar's own item: eased hover/active colours and the 3 px accent bar.
            var item = new Shell.SideNavItem(categories[index].Icon, categories[index].Label) { HorizontalAlignment = HorizontalAlignment.Stretch };
            item.Activated += () => SelectCategory(category);
            _nav[index] = item;
            nav.Children.Add(item);
        }
        body.Children.Add(nav);

        _panels[0] = BuildGeneral();
        _panels[1] = BuildStorage();
        _panels[2] = BuildAbout();
        foreach (UIElement panel in _panels) _column.Children.Add(panel);
        var content = new Grid { Margin = new Thickness(24, 0, 32, 24) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 760 });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(_column);
        _scroller.Content = content;
        Grid.SetColumn(_scroller, 1);
        body.Children.Add(_scroller);
        root.Children.Add(body);

        var footer = new Border { BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 14, 24, 14) };
        Grid.SetRow(footer, 2);
        var footerGrid = new Grid { ColumnSpacing = 10 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var error = new TextBlock { Foreground = Ui.Brush("SystemFillColorCriticalBrush"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 16, 0) };
        _bind.On(vm, () => error.Text = vm.ErrorMessage, nameof(SettingsViewModel.ErrorMessage));
        footerGrid.Children.Add(error);
        var cancel = new Button { Content = L.T("Settings.Cancel"), MinWidth = 88 };
        cancel.Click += (_, _) => RequestClose();
        Grid.SetColumn(cancel, 1);
        footerGrid.Children.Add(cancel);
        var save = new Button { Content = L.T("Settings.Save"), MinWidth = 88, Style = Ui.ButtonStyle("AccentButtonStyle") };
        save.Click += (_, _) => { if (_vm.TrySave()) Finish(SettingsOutcome.Saved); };
        Grid.SetColumn(save, 2);
        footerGrid.Children.Add(save);
        footer.Child = footerGrid;
        root.Children.Add(footer);
        // UserControl draws no Background of its own: the page sits on an in-app acrylic
        // surface, so the page behind is blurred instead of showing through the text. With
        // transparency effects off (or on battery saver) the brush falls back to a solid color.
        Border surface = NativePalette.Themed("StudioSettingsBrush");
        surface.Child = root;
        Content = surface;
        // Tab cycles inside the settings page (WPF TabNavigation=Cycle).
        TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;

        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && IsActiveSession)
            {
                RequestClose();
                e.Handled = true;
            }
        };
        SelectCategory(0);
    }

    internal Task<SettingsOutcome> Completion => _completion.Task;

    internal bool IsActiveSession => !_completion.Task.IsCompleted;

    internal int Category => _category;

    internal SettingsViewModel ViewModel => _vm;

    internal void FocusFirst() => _nav[Math.Max(0, _category)].Focus(FocusState.Programmatic);

    /// <summary>Back arrow, a second gear click and Escape all ask to leave; unsaved edits are
    /// confirmed first.</summary>
    internal void RequestClose()
    {
        if (!IsActiveSession) return;
        if (_vm.IsDirty)
        {
            if (_isCloseFlowRunning) return;
            _isCloseFlowRunning = true;
            _ = RunCloseConfirmationAsync();
            return;
        }
        Finish(SettingsOutcome.Cancelled);
    }

    private async Task RunCloseConfirmationAsync()
    {
        try
        {
            bool? decision = await _dialogs.ThreeWayAsync(
                L.T("有未保存的更改"),
                L.T("设置更改尚未保存。要保存吗？"),
                L.T("Settings.Save"),
                L.T("不保存"));
            if (decision is true)
            {
                if (_vm.TrySave()) Finish(SettingsOutcome.Saved);
                return;
            }
            if (decision is false) Finish(SettingsOutcome.Cancelled);
        }
        finally
        {
            _isCloseFlowRunning = false;
        }
    }

    private void Finish(SettingsOutcome outcome)
    {
        if (!IsActiveSession) return;
        _vm.CancelPendingOperations();
        _bind.Dispose();
        _completion.TrySetResult(outcome);
    }

    internal void SelectCategory(int index)
    {
        for (int i = 0; i < _nav.Length; i++)
        {
            bool active = i == index;
            _nav[i].IsActive = active;
            _panels[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_category != index && _category >= 0 && IsLoaded)
        {
            _scroller.ChangeView(null, 0, null, true);
            StudioMotion.Enter(_column, 8);
        }
        _category = index;
    }

    // ---- Categories ----

    private static StackPanel PanelHead(string title, string subtitle)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontSize = 22 });
        if (subtitle.Length > 0)
        {
            TextBlock sub = Ui.Label(subtitle, "BodyTextBlockStyle", Ui.Brush("TextFillColorSecondaryBrush"));
            sub.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(sub);
        }
        return panel;
    }

    /// <summary>The WPF SectionCard: an icon and header over the card body.</summary>
    private static Border Section(string header, PackIconLucideKind icon, UIElement body, double top = 16)
    {
        var stack = new StackPanel();
        var head = Ui.IconText(icon, header, Ui.Brush("TextFillColorSecondaryBrush"));
        ((TextBlock)head.Children[1]).FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        head.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(head);
        stack.Children.Add(body);
        return new Border
        {
            Margin = new Thickness(0, top, 0, 0),
            Padding = new Thickness(18, 16, 18, 16),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            Child = stack,
        };
    }

    private UIElement BuildGeneral()
    {
        StackPanel panel = PanelHead(L.T("Settings.General"), L.T("Settings.GeneralPreferences"));
        var theme = new StackPanel();
        theme.Children.Add(new TextBlock { Text = L.T("Settings.Theme"), Margin = new Thickness(0, 0, 0, 8) });
        // The WPF SegmentedControl, three cells: the thumb slides to the chosen theme.
        string[] labels = [L.T("Settings.Dark"), L.T("Settings.Light"), L.T("Settings.System")];
        var segments = new Common.SegmentedControl(labels, () => _vm.ThemeIndex, index => _vm.ThemeIndex = index) { Width = 330, HorizontalAlignment = HorizontalAlignment.Left };
        _bind.On(_vm, segments.Refresh, nameof(SettingsViewModel.ThemeIndex));
        theme.Children.Add(segments);
        panel.Children.Add(Section(L.T("Settings.Appearance"), PackIconLucideKind.Palette, theme, 20));

        var language = new ComboBox { MinWidth = 220 };
        foreach (string item in new[] { L.T("Settings.System"), L.T("Settings.SimplifiedChinese"), L.T("Settings.TraditionalChinese"), "English", "日本語", "Türkçe", "Español", "Čeština" })
            language.Items.Add(item);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(language, L.T("Settings.Language"));
        _bind.On(_vm, () => { if (language.SelectedIndex != _vm.LanguageIndex) language.SelectedIndex = _vm.LanguageIndex; }, nameof(SettingsViewModel.LanguageIndex));
        language.SelectionChanged += (_, _) => { if (language.SelectedIndex >= 0) _vm.LanguageIndex = language.SelectedIndex; };
        panel.Children.Add(Section(L.T("Settings.Language"), PackIconLucideKind.Languages, language));

        var resolution = new StackPanel { Spacing = 6 };
        var size = new ComboBox { MinWidth = 220 };
        size.Items.Add(L.T("Settings.DefaultDiscResolution"));
        size.Items.Add("16384 × 16384 (16K)");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(size, L.T("Settings.DiscResolution"));
        _bind.On(_vm, () => size.SelectedIndex =
            _vm.GenerationCanvasSize == Imaging.RingImageQuality.HighResolutionGenerationSize ? 1 : 0,
            nameof(SettingsViewModel.GenerationCanvasSize));
        size.SelectionChanged += (_, _) =>
        {
            if (size.SelectedIndex >= 0)
                _vm.GenerationCanvasSize = size.SelectedIndex == 1
                    ? Imaging.RingImageQuality.HighResolutionGenerationSize : Imaging.RingImageQuality.GenerationSize;
        };
        resolution.Children.Add(size);
        resolution.Children.Add(Common.PageChrome.Hint(L.T("Settings.DiscResolutionHint")));
        panel.Children.Add(Section(L.T("Settings.DiscResolution"), PackIconLucideKind.Image, resolution));
        return panel;
    }

    private UIElement BuildStorage()
    {
        StackPanel panel = PanelHead(L.T("Settings.Storage"), L.T("Settings.DefaultLocationsForNewProjectsAndTemporaryFiles"));
        var locations = new StackPanel();
        locations.Children.Add(PathRow(L.T("Settings.DefaultProjectLocation"), 0,
            nameof(SettingsViewModel.DefaultProjectDirectory), () => _vm.DefaultProjectDirectory, v => _vm.DefaultProjectDirectory = v,
            _vm.DefaultProjectDirectoryPlaceholder, () => _vm.BrowseDefaultProjectDirectoryCommand.Execute(null), () => _vm.ResetDefaultProjectDirectoryCommand.Execute(null)));
        locations.Children.Add(PathRow(L.T("Settings.CacheLocation"), 18,
            nameof(SettingsViewModel.CacheDirectory), () => _vm.CacheDirectory, v => _vm.CacheDirectory = v,
            _vm.DefaultCacheDirectoryPlaceholder, () => _vm.BrowseCacheDirectoryCommand.Execute(null), () => _vm.ResetCacheDirectoryCommand.Execute(null)));
        panel.Children.Add(Section(L.T("Settings.Locations"), PackIconLucideKind.FolderCog, locations, 20));

        var cache = new StackPanel();
        var usage = new Grid();
        usage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        usage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var used = new TextBlock();
        var active = new TextBlock { FontSize = 12, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        Grid.SetColumn(active, 1);
        usage.Children.Add(used);
        usage.Children.Add(active);
        var message = new TextBlock { FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Foreground = Ui.Brush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap };
        _bind.On(_vm, () =>
        {
            used.Text = _vm.CacheUsageText;
            active.Text = _vm.ActiveCacheDirectory;
            ToolTipService.SetToolTip(active, _vm.ActiveCacheDirectory);
            message.Text = _vm.CacheMessage;
        }, nameof(SettingsViewModel.CacheUsageText), nameof(SettingsViewModel.ActiveCacheDirectory), nameof(SettingsViewModel.CacheMessage));
        cache.Children.Add(usage);
        cache.Children.Add(message);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        var clear = new Button { Content = L.T("Settings.ClearCache") };
        clear.Click += (_, _) => { if (_vm.ClearCacheCommand.CanExecute(null)) _vm.ClearCacheCommand.Execute(null); };
        _bind.On(_vm, () => clear.IsEnabled = _vm.ClearCacheCommand.CanExecute(null), nameof(SettingsViewModel.IsBusy));
        var appData = new Button { Content = L.T("Settings.OpenAppDataFolder") };
        appData.Click += (_, _) => _vm.OpenAppDataDirectoryCommand.Execute(null);
        actions.Children.Add(clear);
        actions.Children.Add(appData);
        cache.Children.Add(actions);
        panel.Children.Add(Section(L.T("Settings.Cache"), PackIconLucideKind.Database, cache));
        return panel;
    }

    private FrameworkElement PathRow(string label, double top, string property, Func<string> get, Action<string> set,
        string placeholder, Action browse, Action reset)
    {
        var row = new StackPanel { Margin = new Thickness(0, top, 0, 0) };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var resetButton = new Button { Content = L.T("Settings.Reset"), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12, Padding = new Thickness(8, 2, 8, 2), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        resetButton.Click += (_, _) => reset();
        head.Children.Add(resetButton);
        row.Children.Add(head);
        var field = new Grid { ColumnSpacing = 8 };
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.Children.Add(_bind.TwoWay(new TextBox { PlaceholderText = placeholder }, _vm, property, get, set));
        var browseButton = new Button { Content = L.T("Xaml.Browse") };
        browseButton.Click += (_, _) => browse();
        Grid.SetColumn(browseButton, 1);
        field.Children.Add(browseButton);
        row.Children.Add(field);
        return row;
    }

    private UIElement BuildAbout()
    {
        StackPanel panel = PanelHead(L.T("Xaml.About"), string.Empty);
        var head = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new Image { Source = Ui.AppIcon(), Width = 64, Height = 64, VerticalAlignment = VerticalAlignment.Center });
        var name = new StackPanel { Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = "Disc Image Studio (WinUI)", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.Medium });
        name.Children.Add(new TextBlock { Text = _vm.VersionText, Margin = new Thickness(0, 6, 0, 0), Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
        Grid.SetColumn(name, 1);
        head.Children.Add(name);
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var github = new Button { Content = Ui.IconText(PackIconLucideKind.Github, L.T("Xaml.GitHub")), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        ToolTipService.SetToolTip(github, _vm.RepositoryUrl);
        github.Click += (_, _) => _vm.OpenRepositoryCommand.Execute(null);
        links.Children.Add(github);
        Grid.SetColumn(links, 2);
        head.Children.Add(links);
        panel.Children.Add(head);

        TextBlock description = Ui.Label(L.T("Xaml.DiscImageStudioIsAnAllInOneWorkspace"));
        description.Margin = new Thickness(0, 24, 0, 0);
        panel.Children.Add(description);
        TextBlock license = Ui.Label(L.T("Xaml.ReleasedUnderTheGNUGeneralPublicLicenseV30"), "CaptionTextBlockStyle", Ui.Brush("TextFillColorSecondaryBrush"));
        license.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(license);
        var components = new StackPanel { Margin = new Thickness(0, 20, 0, 0), Spacing = 4 };
        components.Children.Add(Ui.Label(L.T("Xaml.OpenSourceComponents"), "BodyStrongTextBlockStyle"));
        components.Children.Add(Ui.Label(L.T("Xaml.HarmonyOSSansSCHarmonyOSSansFontLicense")));
        components.Children.Add(Ui.Label(L.T("Xaml.MahAppsMetroIconPacksLucideLucideIconsMITLicense")));
        components.Children.Add(Ui.Label(L.T("Xaml.CommunityToolkitMvvmApacheLicense20")));
        components.Children.Add(Ui.Label("Microsoft Windows App SDK 2.7 / WinUI 3"));
        panel.Children.Add(components);
        panel.Children.Add(LicenseExpander(L.T("Xaml.GNUGPLV30OrLaterProjectLicense"), _vm.LicenseText, 240, 20));
        panel.Children.Add(LicenseExpander(L.T("Xaml.ThirdPartyNotices"), _vm.ThirdPartyNoticesText, 240, 8));
        panel.Children.Add(LicenseExpander(L.T("Xaml.HarmonyOSSansFontLicense"), _vm.FontLicenseText, 180, 8));
        return panel;
    }

    private static Expander LicenseExpander(string header, string text, double height, double top) => new()
    {
        Header = header,
        Margin = new Thickness(0, top, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Content = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            Height = height,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = true,
        },
    };
}
