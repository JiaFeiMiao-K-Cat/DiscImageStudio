using System.IO;
using System.Windows;
using Microsoft.Win32;
using DiscImageStudio.Core.Calibration;
using DiscImageStudio.Localization;

namespace DiscImageStudio.AutoCalibration;

public partial class AutoCalibrationView
{
    private DvdOffsetRecord? _dvdOffsetRecord;
    private bool _offsetOperation;

    private void RememberDvdMeasurement(AutoCalibrationResult result, string driveName)
    {
        if (result.Measurement is not { } measurement) return;
        var record = new DvdOffsetRecord(1, Guid.NewGuid(), DateTimeOffset.Now, driveName,
            result.Transport, result.UsableSectors, measurement);
        SetOffsetRecord(record);
        try { record.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimingCalibrationException)
        {
            OffsetStatusText.Text = L.T("AutoCalibration.OffsetRecordWriteFailed");
            _shell.AppendLog($"{OffsetStatusText.Text} {L.Error(ex)}\n");
        }
    }

    private void SetOffsetRecord(DvdOffsetRecord record)
    {
        _dvdOffsetRecord = record;
        DvdOffsetBox.ItemsSource = DvdCompletionCheck.Offsets;
        DvdOffsetBox.SelectedItem = record.Measurement.CompletionOffsetSectors;
        OffsetRecordText.Text = $"{record.CapturedAt:g} · {record.DriveName}";
        OffsetRecordControls.Visibility = Visibility.Visible;
        OffsetStatusText.Text = string.Empty;
    }

    private void UpdateOffsetControls(bool idle)
    {
        if (OffsetControls is null) return;
        OffsetControls.IsEnabled = idle && _result?.Family != TimedDiscFamily.Cd;
        OpenOffsetButton.IsEnabled = _result is null;
        OffsetCancelButton.Visibility = _offsetOperation && IsRunning ? Visibility.Visible : Visibility.Collapsed;
        OffsetCancelButton.IsEnabled = _operation?.IsCancellationRequested == false;
    }

    private async void OnOpenOffsetRecord(object sender, RoutedEventArgs e)
    {
        if (_shell.IsBusy || _result is not null) return;
        var picker = new OpenFileDialog
        {
            Title = L.T("AutoCalibration.OffsetOpen"),
            Filter = L.T("AutoCalibration.OffsetRecordFilter"),
            InitialDirectory = DvdOffsetRecord.DirectoryPath,
        };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunOffsetAsync(async token =>
        {
            var record = await Task.Run(() => DvdOffsetRecord.Load(picker.FileName), token);
            token.ThrowIfCancellationRequested();
            SetOffsetRecord(record);
        });
    }

    private async void OnRefitOffset(object sender, RoutedEventArgs e)
    {
        if (_shell.IsBusy || _result?.Family == TimedDiscFamily.Cd || _dvdOffsetRecord is not { } record
            || DvdOffsetBox.SelectedItem is not int offset) return;
        await RunOffsetAsync(async token =>
        {
            TimedGeometry geometry = await Task.Run(() => TimingCalibrator.RefitDvd(record.Measurement, offset, token), token);
            token.ThrowIfCancellationRequested();
            if (_result is null) PresetName.Text = string.Empty;
            _result = new(TimedDiscFamily.Dvd, geometry, record.UsableSectors, record.Transport);
            _savedPreset = null;
            _percent = 100;
            _rotation = geometry.Rotation;
            OffsetStatusText.Text = L.Format("AutoCalibration.OffsetRefitReady", offset);
            UpdateResult();
        });
    }

    private void OnCreateOffsetCheck(object sender, RoutedEventArgs e)
    {
        if (_shell.IsBusy || _dvdOffsetRecord is not { } record) return;
        string? path = _shell.Dialogs?.PickSave(L.T("AutoCalibration.OffsetTargetFilter"), ".calibration.json",
            $"dvd-check-{record.Id:N}.calibration.json");
        if (path is null) return;
        try
        {
            var target = CalibrationTarget.Create(DvdCompletionCheck.Parameters(record.Measurement.Geometry, record.UsableSectors),
                artwork: CalibrationArtwork.ReferenceCross);
            CalibrationSessionJson.Save(path, new CalibrationSession(target, []));
            OffsetStatusText.Text = L.T("AutoCalibration.OffsetCheckInstructions");
        }
        catch (Exception ex) { ReportOffsetError(ex); }
    }

    private async void OnCompareOffsetCheck(object sender, RoutedEventArgs e)
    {
        if (_shell.IsBusy || _dvdOffsetRecord is not { } record) return;
        string? path = _shell.Dialogs?.PickOpen(title: L.T("AutoCalibration.OffsetCompare"),
            filter: L.T("AutoCalibration.OffsetTargetFilter"));
        if (path is null) return;
        await RunOffsetAsync(async token =>
        {
            DvdCompletionMatch? match = await Task.Run(() => DvdCompletionCheck.Match(record.Measurement,
                record.UsableSectors, CalibrationSessionJson.Load(path), token), token);
            token.ThrowIfCancellationRequested();
            if (match is null)
            {
                OffsetStatusText.Text = L.T("AutoCalibration.OffsetAmbiguous");
                return;
            }
            DvdOffsetBox.SelectedItem = match.OffsetSectors;
            OffsetStatusText.Text = L.Format("AutoCalibration.OffsetMatch", match.OffsetSectors, match.RmsDegrees);
        });
    }

    private async Task RunOffsetAsync(Func<CancellationToken, Task> action)
    {
        OffsetStatusText.Text = string.Empty;
        _offsetOperation = true;
        try
        {
            await RunAsync(CalibrationStage.Fit, async token =>
            {
                try { await action(token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ReportOffsetError(ex);
                    throw;
                }
                _percent = 100;
                SetStage(CalibrationStage.Complete, "AutoCalibration.OffsetTitle");
            });
        }
        finally
        {
            _offsetOperation = false;
            UpdateButtons();
        }
    }

    private void ReportOffsetError(Exception ex) => OffsetStatusText.Text = ex is TimingCalibrationException timing
        ? L.T($"AutoCalibration.{timing.Reason}") : L.Error(ex);
}
