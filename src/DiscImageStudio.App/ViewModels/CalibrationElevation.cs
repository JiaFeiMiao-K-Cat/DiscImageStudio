using System.IO;
using DiscImageStudio.Core.Calibration;

namespace DiscImageStudio.ViewModels;

public partial class CalibrationViewModel
{
    // The photographed target is immutable. The setup fields may already describe
    // the next disc, or contain a partially typed value that cannot yet be parsed.
    internal sealed record ElevationState(
        CalibrationSession? Session, DiscInputSnapshot Inputs, string SelectedDiscType,
        string OutputPath, int Stage, int ExpandedStep, double PhysicalOuterRadiusMm,
        bool IsPhotoStep, bool IsRectificationReady, bool PreviewRectification,
        bool ShowTargetPreview, bool ShowPrediction, int SelectedTraceArm,
        int SelectedRingIndex, bool ThreePointMode, int SelectedArcBand, CalibrationConfirmedFit? PendingFit,
        string? SessionPath);

    internal ElevationState CaptureElevationState() => new(
        _target is null ? null : Session(), DiscInputSnapshot.Capture(_state), SelectedDiscType,
        OutputPath, (int)_stage, StepOneExpanded ? 1 : StepTwoExpanded ? 2 : StepThreeExpanded ? 3 : 0,
        SelectedPhysicalDiscSize.OuterRadiusMm, IsPhotoStep, IsRectificationReady, PreviewRectification,
        ShowTargetPreview, ShowPrediction, SelectedTraceArm, SelectedRingIndex, ThreePointMode, SelectedArcBand,
        PendingFit: ContourConfirmed && _previewReady ? null : CapturePreviewFit(includeRendering: true),
        SessionPath: _sessionPath);

    internal async Task RestoreElevationStateAsync(ElevationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Enum.IsDefined((CalibrationStage)state.Stage) || state.ExpandedStep is < 0 or > 3
            || !DiscTypeChoices.Contains(state.SelectedDiscType) || state.Inputs is null || state.OutputPath is null
            || state.PhysicalOuterRadiusMm is not (40 or 60)
            || state.PendingFit is not null && state.Session is not { ConfirmedFit: null }
            || state.Session?.Photo is { } photo && photo.PhysicalOuterRadiusMm != state.PhysicalOuterRadiusMm
            || state.IsRectificationReady && state.Session?.Photo is null
            || !state.IsPhotoStep && state.Session?.Photo?.RectificationConfirmed != true)
            throw new InvalidDataException();

        // Both .calibration.json and plain .json records can be opened by the editor.
        // Retain the path for future saves without reading or writing it during restart.
        if (state.SessionPath is { } path && (state.Session is null || !Path.IsPathFullyQualified(path)
            || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0
            || Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException();

        if (state.Session is { } session)
        {
            // Validate the candidate against its original target and photo. Only an
            // actual confirmation belongs in the session used to restore the editor.
            (session with { ConfirmedFit = session.ConfirmedFit ?? state.PendingFit }).Validate();
            await RestoreSessionAsync(session, CancellationToken.None, state.IsRectificationReady);
            if (state.PendingFit is { } pending)
                await RestorePreviewFitAsync(pending, CancellationToken.None, confirmed: false);
            if (session.ConfirmedFit is not null && !ContourConfirmed || state.PendingFit is not null && !_previewReady)
                throw new InvalidDataException();
        }

        // Installing a target, restoring a confirmed fit and changing stages all set
        // their own defaults. Reapply the live editor values and accordion last.
        SelectStage((CalibrationStage)state.Stage);
        SelectedDiscType = state.SelectedDiscType;
        state.Inputs.ApplyTo(_state);
        OutputPath = state.OutputPath;
        SelectedPhysicalDiscSize = PhysicalDiscSizeChoices.Single(s => s.OuterRadiusMm == state.PhysicalOuterRadiusMm);
        IsPhotoStep = state.IsPhotoStep;
        PreviewRectification = IsRectificationReady && state.PreviewRectification;
        if (_boundarySegmentIds.Contains(state.SelectedTraceArm)) SelectedTraceArm = state.SelectedTraceArm;
        if ((uint)state.SelectedRingIndex < (uint)RingArcs.Count) SelectedRingIndex = state.SelectedRingIndex;
        ThreePointMode = state.ThreePointMode;
        if ((uint)state.SelectedArcBand < (uint)ArcBandNames.Count) SelectedArcBand = state.SelectedArcBand;
        ShowTargetPreview = state.ShowTargetPreview;
        ShowPrediction = state.ShowPrediction;
        StepOneExpanded = state.ExpandedStep == 1;
        StepTwoExpanded = state.ExpandedStep == 2;
        StepThreeExpanded = state.ExpandedStep == 3;
        _sessionPath = state.SessionPath;
        RefreshCommands();
    }
}
