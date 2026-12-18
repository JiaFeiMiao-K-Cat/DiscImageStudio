using System;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Pages.Common;
using MahApps.Metro.IconPacks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WpfVisibility = System.Windows.Visibility;

namespace DiscImageStudio.WinUI.Pages;

/// <summary>WinUI port of the WPF JobDock: the shell-level task strip under the page. The
/// collapsed row shows what is running and what it produced; burn telemetry adds amount, rate
/// and multiplier over a determinate bar; the expanded row is the run log. It lives in the
/// window chrome, so a job never navigates the user away from the page it was started from.</summary>
internal sealed class JobDock : UserControl
{
    private readonly ShellViewModel _shell;
    private readonly Binder _bind = new();
    private readonly TextBlock _log = new()
    {
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Padding = new Thickness(14, 8, 14, 8),
    };
    private readonly ScrollViewer _logScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border _statusIcon = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
    private bool _attached;

    internal JobDock(ShellViewModel shell)
    {
        _shell = shell;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var strip = new Grid { Margin = new Thickness(14, 0, 10, 0) };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 80 });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.Children.Add(_statusIcon);
        var title = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        _bind.On(shell, () => title.Text = shell.JobTitle, nameof(ShellViewModel.JobTitle));
        Grid.SetColumn(title, 1);
        strip.Children.Add(title);
        var status = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        _bind.On(shell, () => { status.Text = shell.JobStatusText; ToolTipService.SetToolTip(status, shell.JobStatusText); }, nameof(ShellViewModel.JobStatusText));
        Grid.SetColumn(status, 2);
        strip.Children.Add(status);
        var progress = new ProgressBar { Width = 180, Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        _bind.On(shell, () =>
        {
            progress.IsIndeterminate = shell.IsJobProgressIndeterminate;
            progress.Value = shell.JobProgressValue;
            PageChrome.Show(progress, shell.JobProgressVisibility == WpfVisibility.Visible && !shell.IsBurnTelemetryVisible);
        }, nameof(ShellViewModel.IsJobProgressIndeterminate), nameof(ShellViewModel.JobProgressValue),
            nameof(ShellViewModel.JobProgressVisibility), nameof(ShellViewModel.IsBurnTelemetryVisible),
            nameof(ShellViewModel.IsJobRunning), nameof(ShellViewModel.JobHasResult));
        Grid.SetColumn(progress, 3);
        strip.Children.Add(progress);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Button cancel = PageChrome.CommandButton(L.T("Xaml.Cancel"), shell.CancelJobCommand);
        ToolTipService.SetToolTip(cancel, L.T("Xaml.StopTheCurrentTaskIfItSupportsCancellation"));
        _bind.On(shell, () => PageChrome.Show(cancel, shell.CancelJobVisibility == WpfVisibility.Visible),
            nameof(ShellViewModel.CancelJobVisibility), nameof(ShellViewModel.IsJobRunning));
        buttons.Children.Add(cancel);
        Button open = PageChrome.CommandButton(L.T("Xaml.OpenOutputFolder"), shell.OpenOutputCommand);
        Button preview = PageChrome.CommandButton(L.T("Xaml.PreviewOutput"), shell.PreviewLastOutputCommand);
        ToolTipService.SetToolTip(preview, L.T("Xaml.SimulateReadingBackTheMostRecentlyGeneratedFileIn"));
        _bind.On(shell, () =>
        {
            bool results = shell.ResultActionsVisibility == WpfVisibility.Visible;
            PageChrome.Show(open, results);
            PageChrome.Show(preview, results && shell.CanPreviewLastOutputVisibility == WpfVisibility.Visible);
        }, nameof(ShellViewModel.ResultActionsVisibility), nameof(ShellViewModel.CanPreviewLastOutputVisibility),
            nameof(ShellViewModel.JobHasResult), nameof(ShellViewModel.HasJobOutput), nameof(ShellViewModel.CanPreviewLastOutput));
        buttons.Children.Add(open);
        buttons.Children.Add(preview);
        Button clear = PageChrome.CommandButton(L.T("Xaml.ClearLog"), shell.ClearLogCommand);
        _bind.On(shell, () => PageChrome.Show(clear, shell.LogActionsVisibility == WpfVisibility.Visible),
            nameof(ShellViewModel.LogActionsVisibility), nameof(ShellViewModel.HasLogContent));
        buttons.Children.Add(clear);

        // Collapsed points up (tap to expand), expanded points down.
        FrameworkElement chevron = Ui.Icon(PackIconLucideKind.ChevronUp, 16, Ui.Brush("TextFillColorSecondaryBrush"));
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var rotate = new RotateTransform();
        chevron.RenderTransform = rotate;
        var toggle = new Button { Content = chevron, Padding = new Thickness(6), MinWidth = 0, MinHeight = 0, Background = PageChrome.Transparent, BorderThickness = new Thickness(0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, L.T("Xaml.TaskDetails"));
        ToolTipService.SetToolTip(toggle, L.T("Xaml.TaskDetailsLog"));
        toggle.Click += (_, _) => { if (shell.ToggleJobDockCommand.CanExecute(null)) shell.ToggleJobDockCommand.Execute(null); };
        _bind.On(shell, () =>
        {
            PageChrome.Show(toggle, shell.DockToggleVisibility == WpfVisibility.Visible);
            rotate.Angle = shell.IsJobDockExpanded ? 180 : 0;
        }, nameof(ShellViewModel.DockToggleVisibility), nameof(ShellViewModel.IsJobDockExpanded), nameof(ShellViewModel.HasLogContent));
        buttons.Children.Add(toggle);
        Grid.SetColumn(buttons, 4);
        strip.Children.Add(buttons);
        root.Children.Add(strip);

        // Burn telemetry.
        var telemetry = new StackPanel { Margin = new Thickness(14, 0, 14, 10) };
        var numbers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Margin = new Thickness(0, 0, 0, 8) };
        TextBlock Mono() => new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
        TextBlock amount = Mono(), rate = Mono(), multiplier = Mono();
        numbers.Children.Add(amount);
        numbers.Children.Add(rate);
        numbers.Children.Add(multiplier);
        telemetry.Children.Add(numbers);
        var burnBar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = false };
        telemetry.Children.Add(burnBar);
        _bind.On(shell, () =>
        {
            PageChrome.Show(telemetry, shell.IsBurnTelemetryVisible);
            amount.Text = shell.BurnAmountText;
            rate.Text = shell.BurnRateText;
            multiplier.Text = shell.BurnMultiplierText;
            burnBar.Value = shell.JobProgressValue;
        }, nameof(ShellViewModel.IsBurnTelemetryVisible), nameof(ShellViewModel.BurnAmountText),
            nameof(ShellViewModel.BurnRateText), nameof(ShellViewModel.BurnMultiplierText), nameof(ShellViewModel.JobProgressValue));
        Grid.SetRow(telemetry, 1);
        root.Children.Add(telemetry);

        // Run log.
        var logGrid = new Grid();
        _logScroll.Content = _log;
        logGrid.Children.Add(_logScroll);
        var placeholder = new TextBlock
        {
            Text = L.T("Xaml.JobLogPlaceholder"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 8, 14, 8),
            IsHitTestVisible = false,
            Foreground = Ui.Brush("TextFillColorTertiaryBrush"),
        };
        logGrid.Children.Add(placeholder);
        _bind.On(shell, () => PageChrome.Show(placeholder, !shell.HasLogContent), nameof(ShellViewModel.HasLogContent));
        var logHost = new Border
        {
            Height = 200,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = Ui.Brush("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
            Child = logGrid,
        };
        _bind.On(shell, () =>
        {
            bool expanded = shell.IsJobDockExpanded;
            PageChrome.Show(logHost, expanded);
            if (expanded)
            {
                // Re-render on expansion so the tail is measured and shown.
                _log.Text = shell.LogText;
                ScrollToEnd();
            }
        }, nameof(ShellViewModel.IsJobDockExpanded));
        Grid.SetRow(logHost, 2);
        root.Children.Add(logHost);

        _bind.On(shell, UpdateStatusIcon, nameof(ShellViewModel.IsJobRunning), nameof(ShellViewModel.JobHasResult), nameof(ShellViewModel.IsJobDockExpanded));
        ActualThemeChanged += (_, _) => UpdateStatusIcon();

        Content = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = Ui.Brush("SolidBackgroundFillColorSecondaryBrush"),
            BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush"),
            Child = root,
        };
        Loaded += (_, _) =>
        {
            if (_attached) return;
            _attached = true;
            shell.LogAppended += OnLogAppended;
            shell.LogCleared += OnLogCleared;
            _log.Text = shell.LogText;
            ScrollToEnd();
        };
        Unloaded += (_, _) =>
        {
            _attached = false;
            shell.LogAppended -= OnLogAppended;
            shell.LogCleared -= OnLogCleared;
        };
    }

    internal string LogText => _log.Text;

    private void OnLogAppended(string text) => OnUi(() =>
    {
        if (!_attached) return;
        _log.Text += text;
        ScrollToEnd();
    });

    private void OnLogCleared() => OnUi(() => { if (_attached) _log.Text = string.Empty; });

    private void OnUi(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else DispatcherQueue.TryEnqueue(() => action());
    }

    private void UpdateStatusIcon()
    {
        (PackIconLucideKind kind, string brush) = _shell.IsJobRunning
            ? (PackIconLucideKind.LoaderCircle, "AccentFillColorDefaultBrush")
            : _shell.JobHasResult
                ? (PackIconLucideKind.CircleCheck, "SystemFillColorSuccessBrush")
                : (PackIconLucideKind.CircleDashed, "TextFillColorTertiaryBrush");
        _statusIcon.Child = Ui.Icon(kind, 16, Ui.Brush(brush));
    }

    // The viewer can only scroll to text it has measured, so wait for the layout pass.
    private void ScrollToEnd() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
        () => _logScroll.ChangeView(null, _logScroll.ScrollableHeight, null, true));
}
