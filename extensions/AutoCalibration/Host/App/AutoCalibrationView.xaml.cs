using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;

namespace DiscImageStudio.AutoCalibration;

public partial class AutoCalibrationView : UserControl
{
    private readonly ShellViewModel _shell;
    private readonly AutoCalibrationService _calibration;
    private readonly Func<string, string, string, Task<bool>> _confirmDesign;
    private readonly bool _probeOnLoad;
    private bool _initialProbe;
    private bool _needsRefresh;
    private bool _writesDisc;
    private bool _creatingDesign;
    private CancellationTokenSource? _operation;
    private Task _work = Task.CompletedTask;
    private AutoCalibrationResult? _result;
    private RotationCheck? _rotation;
    private (OpticalDiscFamily Family, string Id, string Name)? _savedPreset;
    private CalibrationStage _stage;
    private double _percent;
    private string _statusKey = "AutoCalibration.Idle";
    private Exception? _error;

    internal AutoCalibrationView(ShellViewModel shell, Func<string, string, string, Task<bool>> confirmDesign, bool probeOnLoad)
    {
        _shell = shell;
        _calibration = new AutoCalibrationService(shell.OpticalBurner,
            (drive, media) => Dispatcher.InvokeAsync(() => shell.ConfirmAsync(
                L.T("确认清除盘片数据"),
                L.F($"光驱：{drive}\n盘片：{media}\n\n")
                    + L.T("继续刻录将先擦除盘片，原有数据将丢失。是否继续？"),
                L.T("擦除并刻录"))).Task.Unwrap().GetAwaiter().GetResult(),
            (key, detail) => Dispatcher.InvokeAsync(() =>
            {
                string message = L.T("AutoCalibration." + key);
                shell.AppendLog($"{message} {detail}\n");
                shell.ShowToast(L.T("AutoCalibration.Title"), message, ToastKind.Warning);
            }));
        _confirmDesign = confirmDesign;
        _probeOnLoad = probeOnLoad;
        InitializeComponent();
        Loaded += OnLoaded;
        _shell.BusyChanged += UpdateButtons;
        SetStage(CalibrationStage.Idle);
        UpdateSelection();
        UpdateButtons();
    }

    internal bool IsRunning => _operation is not null;

    internal Task CancelAndWaitAsync()
    {
        Cancel();
        return _work;
    }

    private AutoCalibrationDisc? Selected => DriveBox.SelectedItem as AutoCalibrationDisc;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_probeOnLoad && !_initialProbe && AutoCalibrationService.IsAvailable && !_shell.IsBusy)
            await RefreshAsync();
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private Task RefreshAsync()
    {
        if (_shell.IsBusy || !AutoCalibrationService.IsAvailable || _result is not null) return Task.CompletedTask;
        string? previousId = Selected?.Id;
        _initialProbe = true;
        _needsRefresh = false;
        _savedPreset = null;
        _rotation = null;
        UpdateResult();
        DriveBox.ItemsSource = null;
        return RunAsync(CalibrationStage.Probe, async token =>
        {
            AutoCalibrationDisc[] drives = await _calibration.GetDrivesAsync(token);
            DriveBox.ItemsSource = drives;
            DriveBox.SelectedItem = drives.FirstOrDefault(drive => drive.Id == previousId) ?? drives.FirstOrDefault();
            SetStage(CalibrationStage.Idle, drives.Length == 0 ? "AutoCalibration.NoDrives" : "AutoCalibration.Idle");
        });
    }

    private void OnDriveChanged(object sender, SelectionChangedEventArgs e)
    {
        ConfirmWrite.IsChecked = false;
        UpdateSelection();
        UpdateButtons();
    }

    private void OnConsentChanged(object sender, RoutedEventArgs e) => UpdateButtons();

    private void UpdateSelection()
    {
        ConfirmWrite.Visibility = !_needsRefresh && Selected?.Mode is (AutoCalibrationMode.Blank or AutoCalibrationMode.Erase)
            ? Visibility.Visible : Visibility.Collapsed;
        ConfirmText.Text = L.T(Selected?.Mode == AutoCalibrationMode.Erase
            ? "AutoCalibration.ConfirmErase" : "AutoCalibration.ConfirmBurn");
        MediaText.Text = Selected switch
        {
            { } when _needsRefresh && !IsRunning && _result is null && _savedPreset is null
                => L.T("AutoCalibration.RefreshBeforeRetry"),
            { Mode: AutoCalibrationMode.Empty } => L.T("AutoCalibration.Media.Empty"),
            { } disc => L.Format("AutoCalibration.Media", disc.MediaType, L.T($"AutoCalibration.Media.{disc.Mode}")),
            _ => L.T("AutoCalibration.SelectDrive"),
        };
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } disc || !CanStart()) return;
        Enum.TryParse((QualityBox.SelectedItem as ComboBoxItem)?.Tag as string, ignoreCase: true, out CalibrationQuality quality);
        _writesDisc = disc.Mode is AutoCalibrationMode.Blank or AutoCalibrationMode.Erase;
        _needsRefresh = true;
        await RunAsync(CalibrationStage.Start, async token =>
        {
            UpdateSelection();
            ConfirmWrite.IsChecked = false;
            IProgress<TimingProgress> progress = new Progress<TimingProgress>(message =>
            {
                if (_operation?.Token == token) ReportProgress(message);
            });
            _result = await _calibration.CalibrateAsync(disc, quality, progress.Report, token);
            RememberDvdMeasurement(_result, disc.DisplayName);
            _shell.AppendLog(L.Format("AutoCalibration.MeasurementLog", _result.Transport,
                _result.Geometry.Rotation.SpeedKbps, _result.Geometry.Rotation.Rpm, _result.Geometry.Rotation.CacheMode,
                _result.Geometry.Points, _result.Geometry.FitRmsDeg, _result.Geometry.RepeatErrorDeg) + "\n");
            _percent = 100;
            SetStage(CalibrationStage.Complete);
            PresetName.Text = string.Empty;
            UpdateResult();
            await Dispatcher.InvokeAsync(() =>
            {
                if (IsVisible)
                {
                    ResultCard.BringIntoView();
                    PresetName.Focus();
                }
            }, DispatcherPriority.Loaded);
            _shell.ShowToast(L.T("AutoCalibration.ResultTitle"), L.T("AutoCalibration.Completed"), ToastKind.Success);
        });
        // The medium can change during a run. Keep the reference drive visible and
        // require a fresh probe before the next start.
        UpdateSelection();
    }

    private Task RunAsync(CalibrationStage stage, Func<CancellationToken, Task> work)
    {
        _work = RunCoreAsync(stage, work);
        return _work;
    }

    private async Task RunCoreAsync(CalibrationStage stage, Func<CancellationToken, Task> work)
    {
        using var operation = new CancellationTokenSource();
        _operation = operation;
        _percent = 0;
        _shell.BeginDockJob(L.T("AutoCalibration.Title"), determinate: stage != CalibrationStage.Probe);
        _shell.SetBusy(true);
        _shell.SetAutoCalibrationCancellation(Cancel);
        SetStage(stage);
        UpdateButtons();
        try
        {
            await work(operation.Token);
            _shell.CompleteDockJob(StatusText.Text);
        }
        catch (OperationCanceledException)
        {
            SetStage(CalibrationStage.Stopped, "AutoCalibration.Cancelled");
            _shell.AbortDockJob(StatusText.Text, expandLog: false);
        }
        catch (Exception ex)
        {
            SetError(ex);
            _shell.AppendLog(StatusText.Text + "\n");
            _shell.AbortDockJob(StatusText.Text, expandLog: false);
        }
        finally
        {
            _operation = null;
            _shell.SetAutoCalibrationCancellation(null);
            _shell.SetBusy(false);
            UpdateButtons();
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Cancel();

    private void Cancel()
    {
        if (_operation is null || _operation.IsCancellationRequested) return;
        _operation.Cancel();
        SetStage(CalibrationStage.Stopped, "AutoCalibration.Cancelling");
        UpdateButtons();
    }

    private void ReportProgress(TimingProgress message)
    {
        if (_operation?.IsCancellationRequested != false || !Enum.TryParse(message.Stage, out CalibrationStage stage)) return;
        _percent = Math.Max(_percent, AutoCalibrationProgress.Overall(stage, message.Percent, _writesDisc));
        if (message.Rotation is { } rotation) _rotation = rotation;
        SetStage(stage);
    }

    private void SetStage(CalibrationStage stage, string? statusKey = null)
    {
        _stage = stage;
        _error = null;
        _statusKey = statusKey ?? (stage switch
        {
            CalibrationStage.Idle => "AutoCalibration.Idle",
            CalibrationStage.Complete => "AutoCalibration.Completed",
            _ => $"AutoCalibration.Stage.{stage}",
        });
        UpdateStatus();
    }

    private void SetError(Exception ex)
    {
        if (_result is null && _savedPreset is null) _stage = CalibrationStage.Stopped;
        _error = ex;
        UpdateStatus();
    }

    private static string CalibrationError(Exception ex)
    {
        if (ex is not TimingCalibrationException timing) return L.Error(ex);
        string message = L.T($"AutoCalibration.{timing.Reason}");
        return string.IsNullOrEmpty(timing.Message) ? message : $"{message}\n{timing.Message}";
    }

    private void UpdateStatus()
    {
        string status = _error is null ? L.T(_statusKey) : CalibrationError(_error);
        if (status != StatusText.Text)
        {
            StatusText.Text = status;
            UIElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        ProgressText.Text = $"{Math.Floor(_percent):0}%";
        TimingText.Text = _rotation is { } timing
            ? L.Format("AutoCalibration.Rotation", timing.SpeedKbps, timing.Rpm, timing.CacheMode, timing.PeriodSpreadPercent)
            : string.Empty;
        TimingText.Visibility = _rotation is null ? Visibility.Collapsed : Visibility.Visible;
        DiscAnimation.SetProgress(_stage, _percent);
        if (IsRunning) _shell.ReportDockJob(status, _percent);
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => UpdateButtons();

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_shell.IsBusy || _result is not { } result
            || string.IsNullOrWhiteSpace(PresetName.Text)) return;
        try
        {
            TimedGeometry preset = result.Geometry;
            OpticalDiscFamily discFamily = ValidatePreset(preset, result.Family);
            HashSet<string> previousIds = PresetIds().ToHashSet(StringComparer.Ordinal);
            string name = _shell.State.AddUserPreset(discFamily, PresetName.Text.Trim(), preset.InnerRadiusMm,
                preset.OuterRadiusMm, preset.TotalSectors, preset.PitchLinear, preset.PitchQuadratic,
                preset.PitchCubic, usableSectors: result.UsableSectors);
            // AddUserPreset appends to the user catalog; the refreshed list
            // preserves that order even when multiple presets share a name.
            string id = PresetIds().Last(value => value.StartsWith("user-", StringComparison.Ordinal)
                && !previousIds.Contains(value));
            _shell.Calibration.Parameters.UsePresetCatalog(_shell.State);
            _savedPreset = (discFamily, id, name);
            _result = null;
            _error = null;
            _statusKey = "AutoCalibration.PresetSaved";
            _shell.AppendLog(L.Format("AutoCalibration.Saved", name) + "\n");
            UpdateStatus();
            UpdateResult();

            if (await _confirmDesign(L.T("AutoCalibration.PresetSaved"),
                L.Format("AutoCalibration.DesignPrompt", name), L.T("AutoCalibration.CreateDesign")))
                await OpenDesignAsync();

            IEnumerable<string> PresetIds() => discFamily == OpticalDiscFamily.Dvd
                ? _shell.State.DvdPresets.Select(value => value.Id)
                : _shell.State.CdPresets.Select(value => value.Id);
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
    }

    private async void OnNewDesign(object sender, RoutedEventArgs e)
    {
        try { await OpenDesignAsync(); }
        catch (Exception ex) { SetError(ex); }
    }

    private async Task OpenDesignAsync()
    {
        if (_creatingDesign || _shell.IsBusy || _savedPreset is not { } saved) return;
        _creatingDesign = true;
        UpdateButtons();
        try { await _shell.RequestNewProjectFromTemplateAsync(saved.Family, saved.Id); }
        finally { _creatingDesign = false; UpdateButtons(); }
    }

    private static OpticalDiscFamily ValidatePreset(TimedGeometry preset, TimedDiscFamily family)
    {
        if (family == TimedDiscFamily.Cd)
        {
            new CdDiscParameters(preset.InnerRadiusMm, preset.OuterRadiusMm, preset.TotalSectors,
                PitchLinear: preset.PitchLinear, PitchQuadratic: preset.PitchQuadratic,
                PitchCubic: preset.PitchCubic).Validate();
            return OpticalDiscFamily.CompactDisc;
        }
        new DvdStreamingOptions(preset.TotalSectors, preset.InnerRadiusMm, preset.OuterRadiusMm,
            PitchLinear: preset.PitchLinear, PitchQuadratic: preset.PitchQuadratic,
            PitchCubic: preset.PitchCubic).Validate();
        return OpticalDiscFamily.Dvd;
    }

    private void UpdateResult()
    {
        SettingsCard.Visibility = _result is null ? Visibility.Visible : Visibility.Collapsed;
        ResultCard.Visibility = _result is not null || _savedPreset is not null ? Visibility.Visible : Visibility.Collapsed;
        ResultCard.Margin = _savedPreset is not null ? new Thickness(0, 12, 0, 0) : new Thickness(0);
        NamePanel.Visibility = _result is not null ? Visibility.Visible : Visibility.Collapsed;
        DesignButton.Visibility = _savedPreset is not null ? Visibility.Visible : Visibility.Collapsed;
        DvdOffsetHint.Visibility = _result?.Family == TimedDiscFamily.Dvd || _savedPreset?.Family == OpticalDiscFamily.Dvd
            ? Visibility.Visible : Visibility.Collapsed;
        if (_result is { } result)
        {
            var preset = result.Geometry;
            ResultTitle.Text = L.T("AutoCalibration.ResultTitle");
            ResultText.Text = L.Format("AutoCalibration.Geometry", preset.InnerRadiusMm, preset.OuterRadiusMm,
                preset.TotalSectors, preset.FitRmsDeg);
            ResultText.Text += "\n" + L.Format("AutoCalibration.Holdout", preset.RepeatErrorDeg,
                preset.MinMeasuredRadiusMm, preset.MaxMeasuredRadiusMm);
            if (result.Family == TimedDiscFamily.Cd) ResultText.Text += "\n" + L.T("AutoCalibration.ExperimentalCd");
        }
        else if (_savedPreset is { } saved)
        {
            ResultTitle.Text = L.T("AutoCalibration.PresetSaved");
            ResultText.Text = saved.Name;
        }
        UpdateButtons();
    }

    internal void Relocalize()
    {
        UpdateStatus();
        UpdateSelection();
        UpdateResult();
        SetOffsetMessage(_offsetMessage);
    }

    private bool CanStart() => !_shell.IsBusy && !_needsRefresh && _result is null && _savedPreset is null && (Selected?.Mode switch
    {
        AutoCalibrationMode.Ready => true,
        AutoCalibrationMode.Blank or AutoCalibrationMode.Erase => ConfirmWrite.IsChecked == true,
        _ => false,
    });

    private void UpdateButtons()
    {
        if (SaveButton is null) return;
        bool idle = !_shell.IsBusy && !_creatingDesign && AutoCalibrationService.IsAvailable;
        bool settingsEditable = idle && _result is null;
        DriveBox.IsEnabled = settingsEditable;
        QualityBox.IsEnabled = settingsEditable;
        ConfirmWrite.IsEnabled = settingsEditable;
        RefreshButton.IsEnabled = settingsEditable;
        StartButton.IsEnabled = CanStart();
        StartButton.Visibility = IsRunning || _result is not null || _savedPreset is not null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = IsRunning ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = _operation?.IsCancellationRequested == false;
        SaveButton.IsEnabled = idle && !string.IsNullOrWhiteSpace(PresetName.Text);
        DesignButton.IsEnabled = idle;
        UpdateOffsetControls(idle);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateWorkspaceLayout();

    private void OnWorkScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportHeightChange != 0) UpdateWorkspaceLayout();
    }

    private void UpdateWorkspaceLayout()
    {
        if (SettingsPanel is null) return;
        bool stacked = ActualWidth < 710;
        GapColumn.Width = new GridLength(stacked ? 0 : 16);
        SettingsColumn.Width = stacked ? new GridLength(0) : (GridLength)FindResource("SidePanelWidth");
        Grid.SetColumn(SettingsPanel, stacked ? 0 : 2);
        Grid.SetRow(SettingsPanel, stacked ? 1 : 0);
        SettingsPanel.Margin = stacked ? new Thickness(0, 12, 0, 0) : new Thickness(0);
        StageRow.Height = stacked ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        StageCard.MinHeight = stacked ? 345 : 430;
        DiscViewbox.MaxHeight = stacked ? 272 : 352;
        WorkArea.MinHeight = stacked ? 0 : Math.Max(0, WorkScroll.ViewportHeight - 1);
    }
}
