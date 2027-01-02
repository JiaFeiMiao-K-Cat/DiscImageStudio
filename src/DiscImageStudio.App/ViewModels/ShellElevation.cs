using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;

namespace DiscImageStudio.ViewModels;

internal sealed record ElevationSnapshot(
    Workspace Workspace, Workspace ReturnPage, ProjectDraft? Project, CalibrationViewModel.ElevationState Calibration);

// A .discproj deliberately excludes preview geometry and requires a valid output
// path. Carry the live editor values alongside it, without invoking Save.
internal sealed record ProjectDraft(ProjectDocument Document, DiscInputSnapshot Inputs, bool IsDirty,
    int SelectedLayer, string OutputPath, string ReadBackPath, string PreviewSize, string Samples,
    string Inner, string Outer, string Linear, string Quadratic, string Cubic, string? FilePath = null)
{
    internal static ProjectDraft Capture(ProjectDocument current, DiscParametersState s, DesignViewModel design, bool dirty)
    {
        var doc = current with
        {
            // Keep the last valid geometry here. Inputs carries the editor strings,
            // even when a field is in the middle of being typed.
            Outputs = ProjectSession.CaptureOutputs(current, s, forRestart: true),
            Tone = ProjectSession.CaptureTone(current, s),
            BluRay = ProjectSession.CaptureBluRay(current, s),
            Layers = design.CaptureLayers(),
            ThumbnailPngBase64 = null,
        };
        int index = design.SelectedLayer is { } layer ? design.Layers.IndexOf(layer) : -1;
        var inputs = DiscInputSnapshot.Capture(s);
        return current.Family switch
        {
            OpticalDiscFamily.Dvd => new(doc, inputs, dirty, index, s.DvdOutputPath, s.DvdIsoPath,
                s.DvdPreviewSize, s.DvdSamplesPerSector, s.DvdActualInnerRadius, s.DvdActualOuterRadius,
                s.DvdActualPitchLinear, s.DvdActualPitchQuadratic, s.DvdActualPitchCubic),
            OpticalDiscFamily.BluRay => new(doc, inputs, dirty, index, s.BdOutputPath, s.BdIsoPath,
                s.BdPreviewSize, "", s.BdActualInnerRadius, s.BdActualOuterRadius,
                s.BdActualPitchLinear, s.BdActualPitchQuadratic, s.BdActualPitchCubic),
            _ => new(doc, inputs, dirty, index, s.CdOutputPath, s.CdTrackPath,
                s.CdPreviewSize, s.CdSamplesPerSector, s.CdActualInnerRadius, s.CdActualOuterRadius,
                s.CdActualPitchLinear, s.CdActualPitchQuadratic, s.CdActualPitchCubic),
        };
    }

    internal void ApplyTo(DiscParametersState s)
    {
        Inputs.ApplyTo(s);
        switch (Document.Family)
        {
            case OpticalDiscFamily.Dvd:
                (s.DvdOutputPath, s.DvdIsoPath, s.DvdPreviewSize, s.DvdSamplesPerSector) = (OutputPath, ReadBackPath, PreviewSize, Samples);
                (s.DvdActualInnerRadius, s.DvdActualOuterRadius) = (Inner, Outer);
                (s.DvdActualPitchLinear, s.DvdActualPitchQuadratic, s.DvdActualPitchCubic) = (Linear, Quadratic, Cubic);
                break;
            case OpticalDiscFamily.BluRay:
                (s.BdOutputPath, s.BdIsoPath, s.BdPreviewSize) = (OutputPath, ReadBackPath, PreviewSize);
                (s.BdActualInnerRadius, s.BdActualOuterRadius) = (Inner, Outer);
                (s.BdActualPitchLinear, s.BdActualPitchQuadratic, s.BdActualPitchCubic) = (Linear, Quadratic, Cubic);
                break;
            default:
                (s.CdOutputPath, s.CdTrackPath, s.CdPreviewSize, s.CdSamplesPerSector) = (OutputPath, ReadBackPath, PreviewSize, Samples);
                (s.CdActualInnerRadius, s.CdActualOuterRadius) = (Inner, Outer);
                (s.CdActualPitchLinear, s.CdActualPitchQuadratic, s.CdActualPitchCubic) = (Linear, Quadratic, Cubic);
                s.CdVolumeLabel = Document.Outputs.VolumeLabel;
                break;
        }
    }
}

public partial class ShellViewModel
{
    private readonly Func<ElevationSnapshot, Task>? _openElevated;
    internal bool IsElevatedRestart { get; private set; }
    public bool CanRequestElevation => _openElevated is not null && !IsElevatedRestart;
    public IAsyncRelayCommand OpenElevatedCommand { get; }
    internal bool IsRecorderBusy => IsBusy || OpenElevatedCommand?.IsRunning == true;

    private int _projectFileOperations;

    private bool CanOpenElevated() => CanRequestElevation && Burn.IsSetupEnabled && CalibrationBurn.IsSetupEnabled
        && !Burn.IsBurnRunning && !CalibrationBurn.IsBurnRunning && _projectFileOperations == 0
        && Design.ImportImagesCommand.CanExecute(null);

    // Opening a recent project, saving from the title bar, and saving before
    // replacing a project do not all run through the same command.
    private async Task WithProjectFileAsync(Func<Task> operation)
    {
        _projectFileOperations++;
        OpenElevatedCommand.NotifyCanExecuteChanged();
        try { await operation(); }
        finally
        {
            _projectFileOperations--;
            OpenElevatedCommand.NotifyCanExecuteChanged();
        }
    }

    private void ElevationAvailabilityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(BurnViewModel.IsSetupEnabled) or nameof(BurnViewModel.IsBurnRunning))
            OpenElevatedCommand.NotifyCanExecuteChanged();
    }

    private async Task OpenElevatedAsync()
    {
        bool Denied() => Drive.ShowDriveElevation || (CurrentWorkspace switch
        {
            Workspace.Burn => Burn.ShowDriveElevation,
            Workspace.CalibrationBurn => CalibrationBurn.ShowDriveElevation,
            Workspace.Calibration => Calibration.ShowDriveElevation,
            _ => false,
        });

        if (!CanOpenElevated() || !Denied()) return;
        try
        {
            if (!await ConfirmAsync(L.T("DriveAccess.ConfirmTitle"), L.T("DriveAccess.ConfirmBody"),
                L.T("DriveAccess.Continue")) || !CanOpenElevated() || !Denied()) return;
            await _openElevated!(CaptureElevationSnapshot());
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            // The user dismissed the Windows consent dialog.
        }
        catch (Exception exception)
        {
            AppendLog(JobDiagnostics.FormatLog(L.T("DriveAccess.Failed"), exception));
            ShowToast(L.T("DriveAccess.Failed"), L.T("DriveAccess.OriginalSafe") + " " + L.Error(exception), ToastKind.Error);
        }
    }

    internal ElevationSnapshot CaptureElevationSnapshot() => new(CurrentWorkspace, _calibrationReturnPage,
        IsProjectOpen && CurrentProject is { } current
            ? ProjectDraft.Capture(current, State, Design, IsDirty) with { FilePath = ProjectFilePath } : null,
        Calibration.CaptureElevationState());

    internal async Task RestoreElevationSnapshotAsync(ElevationSnapshot snapshot)
    {
        if (IsProjectOpen || IsBusy || IsElevatedRestart || !Enum.IsDefined(snapshot.Workspace)
            || !Enum.IsDefined(snapshot.ReturnPage) || snapshot.Workspace == Workspace.Home
            || snapshot.Project is null && snapshot.Workspace is not (Workspace.Calibration or Workspace.CalibrationBurn)
            || snapshot.Workspace == Workspace.CalibrationBurn && snapshot.Calibration.Session is null)
            throw new InvalidDataException();

        IsElevatedRestart = true;
        OnPropertyChanged(nameof(ProjectTitleDisplay));
        if (snapshot.Project is { } draft)
        {
            if (draft.FilePath is { } path && (!Path.IsPathFullyQualified(path)
                || !path.EndsWith(ProjectJsonStore.FileExtension, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException();
            ProjectJsonStore.Validate(draft.Document);
            var layers = await Design.PreloadLayerImagesAsync(draft.Document.Layers);
            if (layers.Values.Any(entry => entry.Image is null))
                throw new FileNotFoundException(L.T("部分图层图片无法读取"));
            OpenDocument(draft.FilePath, draft.Document, layers, draft);
            if (Design.Layers.Count != draft.Document.Layers.Count)
                throw new FileNotFoundException(L.T("部分图层图片无法读取"));
            Design.SelectedLayer = Design.Layers.ElementAtOrDefault(draft.SelectedLayer);
        }

        await Calibration.RestoreElevationStateAsync(snapshot.Calibration);
        // Fresh recorder queries only. Never transfer an erase approval or start a burn.
        NavigateTo(snapshot.Workspace);
        _calibrationReturnPage = snapshot.ReturnPage;
        IsDirty = snapshot.Project?.IsDirty == true;
        ShowToast(L.T("DriveAccess.AdminTitle"), L.T("DriveAccess.RestartReady"), ToastKind.Info, TimeSpan.FromSeconds(8));
    }
}
