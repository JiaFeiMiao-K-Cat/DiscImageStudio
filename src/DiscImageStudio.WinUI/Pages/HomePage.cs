using System;
using System.Collections.Specialized;
using System.ComponentModel;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>The WPF HomeView on WinUI: the hero band with the ways into work, the template
/// cards and the recent projects (1–3 columns by width). All actions are HomeViewModel's.</summary>
internal sealed class HomePage : UserControl
{
    private readonly HomeViewModel _home;
    private readonly VariableSizedWrapGrid _templates = new() { Orientation = Orientation.Horizontal, ItemWidth = 156, ItemHeight = 132 };
    private readonly Grid _recents = new();
    private readonly StackPanel _recentSection = new();
    private readonly Button _continue = new();
    private readonly TextBlock _continueName = new() { Margin = new Thickness(8, 0, 0, 0), MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private int _columns = 3;

    internal HomePage(HomeViewModel home)
    {
        _home = home;
        var column = new StackPanel { MaxWidth = 1120, Margin = new Thickness(32, 24, 32, 32) };

        // Hero band: the app's icon and name, with the two ways into work.
        var hero = new Border { Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"), BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(28, 24, 28, 24) };
        var heroGrid = new Grid();
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.Children.Add(new Image { Source = Ui.AppIcon(), Width = 64, Height = 64, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 20, 0) });
        var heroText = new StackPanel();
        Grid.SetColumn(heroText, 1);
        heroText.Children.Add(Ui.Label("Disc Image Studio", "TitleLargeTextBlockStyle"));
        TextBlock subtitle = Ui.Label(L.T("Xaml.CreateAndBurnVisibleArtworkOnOpticalDiscs"), "BodyTextBlockStyle", Ui.Brush("TextFillColorSecondaryBrush"));
        subtitle.Margin = new Thickness(0, 4, 0, 0);
        heroText.Children.Add(subtitle);
        // A wrap panel, as WPF: the three buttons wrap at narrow widths instead of clipping.
        var actions = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
        var newProject = new Button { Style = Ui.ButtonStyle("AccentButtonStyle"), Padding = new Thickness(16, 6, 16, 6), Content = Ui.IconText(PackIconLucideKind.Plus, L.T("Xaml.NewProject"), Ui.Brush("TextOnAccentFillColorPrimaryBrush")) };
        PageChrome.Follow(newProject, _home.NewProjectCommand);
        var openProject = new Button { Padding = new Thickness(16, 6, 16, 6), Content = Ui.IconText(PackIconLucideKind.FolderOpen, L.T("Xaml.OpenProject"), Ui.Brush("AccentTextFillColorPrimaryBrush")) };
        PageChrome.Follow(openProject, _home.OpenProjectCommand);
        StackPanel continueContent = Ui.IconText(PackIconLucideKind.ArrowLeft, L.T("Xaml.BackToProject"), Ui.Brush("AccentTextFillColorPrimaryBrush"));
        _continueName.Foreground = Ui.Brush("TextFillColorTertiaryBrush");
        continueContent.Children.Add(_continueName);
        _continue.Padding = new Thickness(14, 6, 14, 6);
        _continue.Content = continueContent;
        ToolTipService.SetToolTip(_continue, L.T("Xaml.ReturnToTheOpenProjectAndContinueInDesign"));
        PageChrome.Follow(_continue, _home.ContinueProjectCommand);
        foreach (Button action in new[] { newProject, openProject, _continue })
        {
            action.Margin = new Thickness(0, 0, 8, 8);
            actions.Children.Add(action);
        }
        heroText.Children.Add(actions);
        heroGrid.Children.Add(heroText);
        hero.Child = heroGrid;
        column.Children.Add(hero);

        TextBlock templatesTitle = Ui.Label(L.T("Xaml.StartFromATemplate"), "SubtitleTextBlockStyle");
        templatesTitle.Margin = new Thickness(0, 26, 0, 12);
        column.Children.Add(templatesTitle);
        column.Children.Add(_templates);

        // No recents means no section: an empty heading is noise on first run.
        var recentHeader = new Grid { Margin = new Thickness(0, 22, 0, 12) };
        recentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        recentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock recentTitle = Ui.Label(L.T("Xaml.RecentProjects"), "SubtitleTextBlockStyle");
        recentTitle.VerticalAlignment = VerticalAlignment.Center;
        recentHeader.Children.Add(recentTitle);
        var clear = new Button { Content = L.T("Xaml.Clear"), Padding = new Thickness(14, 4, 14, 4), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        PageChrome.Follow(clear, _home.ClearRecentsCommand);
        Grid.SetColumn(clear, 1);
        recentHeader.Children.Add(clear);
        _recentSection.Children.Add(recentHeader);
        _recentSection.Children.Add(_recents);
        _recents.SizeChanged += (_, e) =>
        {
            // Keep a readable project name and path before adding another column.
            int columns = Math.Clamp((int)(e.NewSize.Width / 280), 1, 3);
            if (columns != _columns) { _columns = columns; BuildRecents(); }
        };
        column.Children.Add(_recentSection);

        Content = new ScrollViewer { Content = column, HorizontalScrollMode = ScrollMode.Disabled };

        BuildTemplates();
        BuildRecents();
        ShowProjectState();
        // The page is kept while the window lives and only leaves the tree on navigation, so it
        // listens while loaded and catches up on whatever changed while it was away.
        Loaded += (_, _) =>
        {
            _home.Templates.CollectionChanged += OnTemplatesChanged;
            _home.Recents.CollectionChanged += OnRecentsChanged;
            _home.PropertyChanged += OnHomeChanged;
            BuildTemplates();
            BuildRecents();
        };
        Unloaded += (_, _) =>
        {
            _home.Templates.CollectionChanged -= OnTemplatesChanged;
            _home.Recents.CollectionChanged -= OnRecentsChanged;
            _home.PropertyChanged -= OnHomeChanged;
        };
    }

    internal int TemplateCount => _templates.Children.Count;

    internal int RecentCount => _recents.Children.Count;

    private void OnTemplatesChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildTemplates();

    private void OnRecentsChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildRecents();

    private void OnHomeChanged(object? sender, PropertyChangedEventArgs e) => ShowProjectState();

    private void ShowProjectState()
    {
        _continue.Visibility = _home.IsProjectOpen ? Visibility.Visible : Visibility.Collapsed;
        _continueName.Text = _home.CurrentProjectName;
        _recentSection.Visibility = _home.HasRecents ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildTemplates()
    {
        _templates.Children.Clear();
        foreach (HomeTemplateTile tile in _home.Templates)
        {
            var body = new Grid();
            var stack = new StackPanel();
            var iconBox = new Border { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(4), Background = Ui.Brush("SubtleFillColorSecondaryBrush") };
            FrameworkElement icon = Ui.Icon(tile.Icon, 19, Ui.Brush("AccentTextFillColorPrimaryBrush"));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            iconBox.Child = icon;
            stack.Children.Add(iconBox);
            stack.Children.Add(new TextBlock { Text = tile.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, MinHeight = 36, MaxHeight = 40, Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(new TextBlock { Text = tile.Detail, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), Foreground = Ui.Brush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            body.Children.Add(stack);
            if (tile.HasContributor)
            {
                FrameworkElement sprout = Ui.Icon(PackIconLucideKind.Sprout, 13, Ui.Brush("AccentTextFillColorPrimaryBrush"));
                sprout.HorizontalAlignment = HorizontalAlignment.Right;
                sprout.VerticalAlignment = VerticalAlignment.Top;
                sprout.Margin = new Thickness(0, 3, 1, 0);
                sprout.IsHitTestVisible = true;
                // Shown below the icon, as the WPF tooltip.
                ToolTipService.SetToolTip(sprout, new ToolTip { Content = tile.ContributorToolTip, Placement = Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom });
                body.Children.Add(sprout);
            }
            var card = new Button
            {
                Content = body,
                Width = 148,
                MinHeight = 124,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(12),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            ToolTipService.SetToolTip(card, tile.ToolTipText);
            // WPF TileButton: an accent border on hover.
            card.Resources["ButtonBorderBrushPointerOver"] = Ui.Brush("AccentFillColorDefaultBrush");
            card.Resources["ButtonBorderBrushPressed"] = Ui.Brush("AccentFillColorDefaultBrush");
            PageChrome.Follow(card, _home.TemplateCommand, tile);
            _templates.Children.Add(card);
        }
    }

    private void BuildRecents()
    {
        _recents.Children.Clear();
        _recents.ColumnDefinitions.Clear();
        _recents.RowDefinitions.Clear();
        for (int c = 0; c < _columns; c++) _recents.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int index = 0;
        foreach (RecentProjectTile tile in _home.Recents)
        {
            if (index % _columns == 0) _recents.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = new RecentProjectCard(tile, _home);
            Grid.SetRow(card, index / _columns);
            Grid.SetColumn(card, index % _columns);
            _recents.Children.Add(card);
            index++;
        }
        ShowProjectState();
    }
}
