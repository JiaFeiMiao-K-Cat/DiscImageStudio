using DiscImageStudio.Localization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.BluRay;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Imaging;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;
using DvdImageSolver.Solver;

namespace DiscImageStudio.ViewModels;

/// Live read-back preview pipeline: 450ms debounce, revision-based stale-result discard,
/// running/pending coalescing, cancel-on-change. Drawn on STA worker threads.
///
/// Two input modes share that pipeline:
/// - Calibration preview (default): the input is the source picture and two parameter sets
///   describe it — the generated geometry lays it out, the measured geometry reads it back.
///   Rendering never touches the multi-hundred-megabyte artifact, which is what makes parameter
///   iteration cheap; the price is that the picture is a projection of the source, not a
///   read-back of the bytes that were actually written.
/// - Read-back simulation: the input is the generated burn artifact (CD track or DVD ISO,
///   matching the cdimage calibration model), so the picture shows what the disc really
///   carries. One parameter set describes the measured disc geometry.
public partial class LivePreviewViewModel : ObservableObject
{
    private const int MaximumPreviewSize = 8192;

    private readonly DispatcherTimer _livePreviewTimer;
    private readonly DiscParametersState _state;
    private readonly ShellViewModel _shell;
    private readonly InFlightTaskTracker _inFlightRefreshes = new();

    /// <summary>Exposed for the view's two-way bindings to the shared parameters.</summary>
    public DiscParametersState State => _state;

    public bool IsDvdRgbkDesignPreview => IsCalibrationPreview
        && SelectedFamily == OpticalDiscFamily.Dvd && _state.DvdUseRgbk;

    public bool IsCdRgbkDesignPreview => IsCalibrationPreview
        && SelectedFamily == OpticalDiscFamily.CompactDisc && _state.CdUseRgbk;

    public bool IsBluRayDiffractionDesignPreview => IsCalibrationPreview
        && IsBluRaySelected && _state.BdUseDiffraction;

    public bool IsColorArtworkDesignPreview => IsCdRgbkDesignPreview || IsDvdRgbkDesignPreview
        || IsBluRayDiffractionDesignPreview;

    public string ColorArtworkDesignHint => ColorArtworkModelHint(SelectedFamily);

    public bool ShowProjectionAdvancedOptions => !IsColorArtworkDesignPreview;

    /// <summary>The parameter panel. It is a lens over both disc families, so the family switch
    /// re-points it instead of swapping in a second copy of the panel.</summary>
    public PreviewInspectorViewModel Inspector { get; }

    /// <summary>Workspace navigation for the page header's "下一步" action.</summary>
    public IRelayCommand<Workspace> NavigateCommand => _shell.NavigateCommand;

    /// <summary>Family chip in the page header.</summary>
    public string DiscFamilyLabel => SelectedFamily switch
    {
        OpticalDiscFamily.Dvd => "DVD",
        OpticalDiscFamily.BluRay => "BD",
        _ => "CD",
    };

    /// <summary>Opens the project settings dialog, which owns the generation geometry. The
    /// preview shows that geometry read-only and links here instead of editing it a second
    /// time.</summary>
    public IAsyncRelayCommand EditGeometryCommand => _shell.EditProjectCommand;

    private CancellationTokenSource? _livePreviewCancellation;
    private bool _livePreviewRefreshRunning;
    private bool _livePreviewRefreshPending;
    private bool _isLivePreviewReady;
    private bool _showingDraft;
    private bool _windowClosed;
    private bool _suppressDiscTypeAutoUpdate;
    private bool _suppressPreviewModeAutoUpdate;
    private int _livePreviewRevision;
    private string? _lastLivePreviewPath;
    // True only while the canvas shows a picture the export action can write out: the
    // read-back simulation or the calibration projection. A job's own PNG output takes the
    // canvas over without a file of its own to export, so the action falls back to disabled.
    private bool _downloadablePreview;
    // Catalog key of the canvas title while a result is showing, so a language switch can
    // re-resolve it without rebuilding the picture.
    private string? _resultTitleKey;
    // Completion line of the result currently on screen. It is composed again after a
    // language switch; recomputing the picture itself would cancel a read-back for text only.
    private Func<string>? _readyStatus;
    // Failure line of the most recent refresh, kept for the same reason: a switch must
    // re-word the error rather than replace it with the idle hint.
    private string? _livePreviewFailure;
    // Message the failure toast last carried: refreshes re-run on every parameter
    // change, so the same broken input must not stack identical notices.
    private string? _toastedPreviewFailure;
    private string? _calibratedTrackPath;
    private string? _calibratedIsoPath;
    private string? _calibratedBluRayPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiscFamilyLabel), nameof(IsDvdSelected), nameof(IsCdSelected),
        nameof(IsBluRaySelected))]
    private OpticalDiscFamily _selectedFamily = OpticalDiscFamily.CompactDisc;

    public bool IsCdSelected => SelectedFamily == OpticalDiscFamily.CompactDisc;

    public bool IsDvdSelected => SelectedFamily == OpticalDiscFamily.Dvd;

    public bool IsBluRaySelected => SelectedFamily == OpticalDiscFamily.BluRay;

    /// <summary>False renders the generated artifact (read-back simulation), true renders the
    /// source picture through the generated/measured parameter pair.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadbackPreview))]
    private bool _isCalibrationPreview = true;

    /// <summary>Inverse of <see cref="IsCalibrationPreview"/>, so the view can trigger its
    /// read-back panels without an inverse-binding converter. Settable because the input switch
    /// puts this mode on its right-hand option, and the switch's <c>IsSecondSelected</c> is
    /// two-way: a write lands here and flips the single source of truth.</summary>
    public bool IsReadbackPreview
    {
        get => !IsCalibrationPreview;
        set => IsCalibrationPreview = !value;
    }

    [ObservableProperty]
    private string _resultPreviewTitle = L.T("预览 - CD");

    [ObservableProperty]
    private string _resultPreviewPath = string.Empty;

    [ObservableProperty]
    private string _resultPreviewPlaceholderText = L.T("请先选择生成的 CD 音轨或 ISO。");

    [ObservableProperty]
    private string _statusText = L.T("等待生成的 CD 音轨或 ISO");

    [ObservableProperty]
    private System.Windows.Media.Imaging.BitmapSource? _resultImage;

    [ObservableProperty]
    private DiscPreviewGeometry _previewGeometry;

    [ObservableProperty]
    private bool _hasResultImage;

    [ObservableProperty]
    private bool _hasFileRegionOverlay;

    public LivePreviewViewModel(Dispatcher dispatcher, ShellViewModel shell, DiscParametersState state)
    {
        _shell = shell;
        _state = state;
        Inspector = new PreviewInspectorViewModel(shell, state);
        _state.PropertyChanged += State_PropertyChanged;
        _livePreviewTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450),
        };
        _livePreviewTimer.Tick += (_, _) =>
        {
            _livePreviewTimer.Stop();
            if (!IsCalibrationPreview || _shell.CurrentWorkspace == Workspace.Preview)
                _ = RefreshAsync();
        };
        RefreshCommand = new RelayCommand(RefreshNow);
        DownloadPreviewCommand = new RelayCommand(DownloadPreview, CanDownloadPreview);
    }

    internal bool IsLivePreviewReady => _isLivePreviewReady;

    public RelayCommand RefreshCommand { get; }

    /// <summary>Writes the current preview next to its source file or project.</summary>
    public RelayCommand DownloadPreviewCommand { get; }

    /// <summary>Picks the generated artifact to read back, matching the export page's pickers.</summary>
    public RelayCommand BrowseCdTrackCommand => _shell.BrowseCdTrackCommand;

    public RelayCommand BrowseDvdIsoCommand => _shell.BrowseDvdIsoCommand;

    /// <summary>
    /// Switching to another artifact adopts the geometry it was generated with, so an imported
    /// track or ISO starts from its own parameters instead of whatever was fitted before.
    /// </summary>
    private void State_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DiscParametersState.DvdUseRgbk) or nameof(DiscParametersState.CdUseRgbk)
            or nameof(DiscParametersState.BdUseDiffraction))
        {
            RaiseProjectionMode();
        }
        else if (e.PropertyName == nameof(DiscParametersState.CdTrackPath))
        {
            AdoptTrackMetadata(_state.CdTrackPath.Trim());
            DownloadPreviewCommand.NotifyCanExecuteChanged();
            RaiseEmptyStateAction();
        }
        else if (e.PropertyName == nameof(DiscParametersState.DvdIsoPath))
        {
            AdoptIsoMetadata(_state.DvdIsoPath.Trim());
            DownloadPreviewCommand.NotifyCanExecuteChanged();
            RaiseEmptyStateAction();
        }
        else if (e.PropertyName == nameof(DiscParametersState.BdIsoPath))
        {
            AdoptBluRayMetadata(_state.BdIsoPath.Trim());
            DownloadPreviewCommand.NotifyCanExecuteChanged();
            RaiseEmptyStateAction();
        }
        else if (e.PropertyName is nameof(DiscParametersState.CdImagePath)
            or nameof(DiscParametersState.DvdImagePath)
            or nameof(DiscParametersState.BdImagePath))
        {
            // The calibration preview exports next to its source picture, so editing that path
            // can change whether the export has a destination at all.
            DownloadPreviewCommand.NotifyCanExecuteChanged();
            RaiseEmptyStateAction();
        }
        else if (e.PropertyName is nameof(DiscParametersState.CdOutputPath)
            or nameof(DiscParametersState.DvdOutputPath) or nameof(DiscParametersState.BdOutputPath))
        {
            DownloadPreviewCommand.NotifyCanExecuteChanged();
        }
    }

    // ---- Monitor empty state: the placeholder plus the one jump that fills the gap ----

    /// <summary>The workspace that can produce what the empty monitor is waiting for, or null
    /// once there is nothing to wait for (a result is showing, or the input exists but the
    /// picture is held back by something a jump cannot fix, like an invalid parameter).</summary>
    public Workspace? EmptyStateActionWorkspace
    {
        get
        {
            if (HasResultImage || (IsCalibrationPreview && _shell.Design.IsPreparingFirstPreview))
            {
                return null;
            }

            if (IsCalibrationPreview)
            {
                string imagePath = SelectedFamily switch
                {
                    OpticalDiscFamily.Dvd => _state.DvdImagePath,
                    OpticalDiscFamily.BluRay => _state.BdImagePath,
                    _ => _state.CdImagePath,
                };
                imagePath = imagePath.Trim();
                return imagePath.Length == 0 || !_shell.Design.PreviewSource(imagePath).Exists ? Workspace.Design : null;
            }

            string artifactPath = SelectedFamily switch
            {
                OpticalDiscFamily.Dvd => _state.DvdIsoPath,
                OpticalDiscFamily.BluRay => _state.BdIsoPath,
                _ => _state.CdTrackPath,
            };
            artifactPath = artifactPath.Trim();
            return artifactPath.Length == 0 || !File.Exists(artifactPath) ? Workspace.Export : null;
        }
    }

    /// <summary>Empty label when no jump applies, which keeps the empty-state card's action
    /// hidden instead of navigating to a null workspace.</summary>
    public string EmptyStateActionLabel => EmptyStateActionWorkspace switch
    {
        Workspace.Design => L.T("前往设计"),
        Workspace.Export => L.T("前往导出"),
        _ => string.Empty,
    };

    private void RaiseEmptyStateAction()
    {
        OnPropertyChanged(nameof(EmptyStateActionWorkspace));
        OnPropertyChanged(nameof(EmptyStateActionLabel));
    }

    private void AdoptTrackMetadata(string trackPath)
    {
        if (trackPath.Length == 0
            || string.Equals(trackPath, _calibratedTrackPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _calibratedTrackPath = trackPath;
        CdDataImageMetadata? dataMetadata = CdDataImageMetadata.TryLoad(trackPath);
        if (dataMetadata is not null)
        {
            CdDiscParameters parameters = dataMetadata.Parameters;
            ToneProfile dataTone = dataMetadata.Tone.Normalized();
            _state.CdSectors = parameters.Sectors.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _state.CdUsableSectors = _state.ResolveAdoptedUsableSectors(
                OpticalDiscFamily.CompactDisc, parameters.Sectors, parameters.OutputSectors,
                dataMetadata.FilesAtOuterRing)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            _state.CdInnerRadius = FormatNumber(parameters.InnerRadiusMm);
            _state.CdOuterRadius = FormatNumber(parameters.OuterRadiusMm);
            _state.CdPitchLinear = FormatNumber(parameters.PitchLinear);
            _state.CdPitchQuadratic = FormatNumber(parameters.PitchQuadratic);
            _state.CdPitchCubic = FormatNumber(parameters.PitchCubic);
            _state.CdFilesAtOuterRing = dataMetadata.FilesAtOuterRing;
            _state.ToneDitherStrength = dataTone.DitherStrength;
            _state.ToneLevels = dataTone.Levels;
            _state.ToneBrightness = dataTone.Brightness;
            _state.ToneSrgbLinearization = dataTone.SrgbLinearization;
            _shell.AppendLog(L.F($"[{DateTime.Now:HH:mm:ss}] 已载入 {Path.GetFileName(trackPath)} 的 CD 数据盘几何与文件位置。\n"));
            return;
        }
        CdTrackMetadata? metadata = CdTrackMetadata.TryLoad(trackPath);
        if (metadata is null || metadata.IsRgbk)
        {
            return;
        }

        DiscParametersState state = _state;
        string sectors = metadata.Sectors.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string innerRadius = FormatNumber(metadata.InnerRadiusMm);
        string outerRadius = FormatNumber(metadata.OuterRadiusMm);
        ToneProfile tone = new ToneProfile(
            metadata.ToneDitherStrength,
            metadata.ToneLevels,
            metadata.ToneBrightness,
            metadata.ToneSrgbLinearization).Normalized();
        string adoptedUsable = state.ResolveAdoptedUsableSectors(
            OpticalDiscFamily.CompactDisc, metadata.Sectors, metadata.UsableSectors,
            filesAtOuterRing: false)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (state.CdUsableSectors.Trim() == adoptedUsable
            && state.CdSectors.Trim() == sectors
            && state.CdInnerRadius.Trim() == innerRadius
            && state.CdOuterRadius.Trim() == outerRadius
            && state.CdPitchLinear.Trim() == FormatNumber(metadata.PitchLinear)
            && state.CdPitchQuadratic.Trim() == FormatNumber(metadata.PitchQuadratic)
            && state.CdPitchCubic.Trim() == FormatNumber(metadata.PitchCubic)
            && state.CdInterleave == metadata.Interleaved
            && state.ToneDitherStrength == tone.DitherStrength
            && state.ToneLevels == tone.Levels
            && state.ToneBrightness == tone.Brightness
            && state.ToneSrgbLinearization == tone.SrgbLinearization)
        {
            return;
        }

        state.CdSectors = sectors;
        state.CdUsableSectors = adoptedUsable;
        state.CdInnerRadius = innerRadius;
        state.CdOuterRadius = outerRadius;
        state.CdPitchLinear = FormatNumber(metadata.PitchLinear);
        state.CdPitchQuadratic = FormatNumber(metadata.PitchQuadratic);
        state.CdPitchCubic = FormatNumber(metadata.PitchCubic);
        state.CdInterleave = metadata.Interleaved;
        state.ToneDitherStrength = tone.DitherStrength;
        state.ToneLevels = tone.Levels;
        state.ToneBrightness = tone.Brightness;
        state.ToneSrgbLinearization = tone.SrgbLinearization;
        _shell.AppendLog(
            L.F($"[{DateTime.Now:HH:mm:ss}] 已按 {System.IO.Path.GetFileName(trackPath)} 的生成参数载入标定几何：")
            + L.F($"r0={innerRadius} mm, r1={outerRadius} mm, {sectors} 扇区，交织={metadata.Interleaved}，")
            + L.F($"影调={tone.Levels} 级/{tone.DitherStrength * 100:0}% 抖动。\n"));
    }

    private void AdoptIsoMetadata(string isoPath)
    {
        if (isoPath.Length == 0
            || string.Equals(isoPath, _calibratedIsoPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _calibratedIsoPath = isoPath;
        DvdImageMetadata? metadata = DvdImageMetadata.TryLoad(isoPath);
        if (metadata is null)
        {
            return;
        }

        DiscParametersState state = _state;
        string totalSectors = metadata.TotalSectors.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        string innerRadius = FormatNumber(metadata.InnerRadiusMm);
        string outerRadius = FormatNumber(metadata.OuterRadiusMm);
        string adoptedUsable = state.ResolveAdoptedUsableSectors(
            OpticalDiscFamily.Dvd, metadata.TotalSectors, metadata.UsableSectors,
            metadata.FilesAtOuterRing)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (state.DvdUsableSectors.Trim() == adoptedUsable
            && state.DvdTotalSectors.Trim() == totalSectors
            && state.DvdInnerRadius.Trim() == innerRadius
            && state.DvdOuterRadius.Trim() == outerRadius
            && state.DvdPitchLinear.Trim() == FormatNumber(metadata.PitchLinear)
            && state.DvdPitchQuadratic.Trim() == FormatNumber(metadata.PitchQuadratic)
            && state.DvdPitchCubic.Trim() == FormatNumber(metadata.PitchCubic)
            && state.DvdFilesAtOuterRing == metadata.FilesAtOuterRing)
        {
            return;
        }

        state.DvdTotalSectors = totalSectors;
        state.DvdUsableSectors = adoptedUsable;
        state.DvdInnerRadius = innerRadius;
        state.DvdOuterRadius = outerRadius;
        state.DvdPitchLinear = FormatNumber(metadata.PitchLinear);
        state.DvdPitchQuadratic = FormatNumber(metadata.PitchQuadratic);
        state.DvdPitchCubic = FormatNumber(metadata.PitchCubic);
        state.DvdFilesAtOuterRing = metadata.FilesAtOuterRing;
        _shell.AppendLog(
            L.F($"[{DateTime.Now:HH:mm:ss}] 已按 {System.IO.Path.GetFileName(isoPath)} 的生成参数载入标定几何：")
            + L.F($"r0={innerRadius} mm, r1={outerRadius} mm, {totalSectors} 总扇区；{state.DvdPitchSummary}\n"));
    }

    /// <summary>The BD sidecar restores the geometry, drawing range and mapping polarity used
    /// to produce the ISO. Without it the current project geometry stays in place and the
    /// projection still works, but the file may have been made with different parameters.</summary>
    private void AdoptBluRayMetadata(string isoPath)
    {
        if (isoPath.Length == 0
            || string.Equals(isoPath, _calibratedBluRayPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _calibratedBluRayPath = isoPath;
        BluRayIsoMetadata? metadata = BluRayIsoMetadata.TryLoad(isoPath);
        if (metadata is null)
        {
            _shell.AppendLog(
                L.F($"[{DateTime.Now:HH:mm:ss}] {System.IO.Path.GetFileName(isoPath)} 没有可用的蓝光 sidecar，")
                + L.T("预览继续使用当前工程几何。\n"));
            return;
        }

        DiscParametersState state = _state;
        string sectors = metadata.TotalSectors.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        string innerRadius = FormatNumber(metadata.InnerRadiusMm);
        string outerRadius = FormatNumber(metadata.OuterRadiusMm);
        state.BdTotalSectors = sectors;
        state.BdUsableSectors = state.ResolveAdoptedUsableSectors(
            OpticalDiscFamily.BluRay, metadata.TotalSectors, metadata.UsableSectors,
            metadata.FilesAtOuterRing)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        state.BdInnerRadius = innerRadius;
        state.BdOuterRadius = outerRadius;
        state.BdPitchLinear = FormatNumber(metadata.PitchLinear);
        state.BdPitchQuadratic = FormatNumber(metadata.PitchQuadratic);
        state.BdPitchCubic = FormatNumber(metadata.PitchCubic);
        state.BdActualPitchLinear = FormatNumber(metadata.PitchLinear);
        state.BdActualPitchQuadratic = FormatNumber(metadata.PitchQuadratic);
        state.BdActualPitchCubic = FormatNumber(metadata.PitchCubic);
        state.BdActualInnerRadius = innerRadius;
        state.BdActualOuterRadius = outerRadius;
        state.BdInvertMapping = metadata.InvertMapping;
        state.BdFilesAtOuterRing = metadata.FilesAtOuterRing;
        state.BdDrawingStartSector = metadata.DrawingStartSector.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        state.BdDrawingEndSectorExclusive = metadata.DrawingEndSectorExclusive.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        state.ToneDitherStrength = metadata.Tone.DitherStrength;
        state.ToneLevels = ToneProfile.TwoLevels;
        state.ToneBrightness = metadata.Tone.Brightness;
        state.ToneSrgbLinearization = metadata.Tone.SrgbLinearization;
        _shell.AppendLog(
            L.F($"[{DateTime.Now:HH:mm:ss}] 已按 {System.IO.Path.GetFileName(isoPath)} 的 sidecar 载入几何：")
            + L.F($"r0={innerRadius} mm, r1={outerRadius} mm, {sectors} 扇区，")
            + L.F($"绘图 {metadata.DrawingStartSector}..{metadata.DrawingEndSectorExclusive - 1}，")
            + (metadata.IsDiffraction ? L.T("ColorArtwork.Mode")
                : L.F($"极性={(metadata.InvertMapping ? L.T("反转 3T/6T") : L.T("标准 3T/6T"))}"))
            + "。\n");
    }

    private static string FormatNumber(double value)
        => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Disc-type selection: clear the stale canvas and reschedule.</summary>
    partial void OnSelectedFamilyChanged(OpticalDiscFamily value)
    {
        if (_suppressDiscTypeAutoUpdate)
        {
            return;
        }

        UpdateMode(clearResult: true);
        Schedule();
    }

    /// <summary>Configures the disc type without clearing the canvas (snapshot entry point).</summary>
    internal void SetDiscType(OpticalDiscFamily family, bool clearResult)
    {
        _suppressDiscTypeAutoUpdate = true;
        try
        {
            SelectedFamily = family;
        }
        finally
        {
            _suppressDiscTypeAutoUpdate = false;
        }

        UpdateMode(clearResult);
    }

    internal void SetDiscType(bool dvd, bool clearResult)
        => SetDiscType(dvd ? OpticalDiscFamily.Dvd : OpticalDiscFamily.CompactDisc, clearResult);

    /// <summary>Preview-mode semantics: the input changes, so the stale canvas goes and the
    /// new pipeline runs.</summary>
    partial void OnIsCalibrationPreviewChanged(bool value)
    {
        if (_suppressPreviewModeAutoUpdate)
        {
            return;
        }

        UpdateMode(clearResult: true);
        Schedule();
    }

    /// <summary>Configures the preview mode without clearing the canvas (snapshot entry point).</summary>
    internal void SetPreviewMode(bool calibration, bool clearResult)
    {
        _suppressPreviewModeAutoUpdate = true;
        try
        {
            IsCalibrationPreview = calibration;
        }
        finally
        {
            _suppressPreviewModeAutoUpdate = false;
        }

        UpdateMode(clearResult);
    }

    internal void OnWindowLoaded()
    {
        UpdateMode(clearResult: false);
        Schedule();
    }

    /// <summary>Re-reads the titles, placeholder and inspector hint after a language switch.
    /// A rendered picture is kept; only its caption changes.</summary>
    internal void Relocalize()
    {
        Inspector.Relocalize();
        OnPropertyChanged(nameof(ColorArtworkDesignHint));
        RaiseEmptyStateAction();
        if (!HasResultImage)
        {
            // A scheduled or running refresh owns the status line; resetting the empty state
            // here would claim the preview is idle while the read-back is still working.
            if (!_livePreviewRefreshRunning && !_livePreviewTimer.IsEnabled)
            {
                // The error line is state, not chrome: UpdateMode drops it with the rest of
                // the empty-state text, so it is put back in the new language.
                string? failure = _livePreviewFailure;
                UpdateMode(clearResult: false);
                if (failure is not null)
                {
                    _livePreviewFailure = failure;
                    StatusText = L.F($"实时预览失败：{failure}");
                    ResultPreviewPlaceholderText = StatusText;
                }
            }

            return;
        }

        if (_showingDraft)
            StatusText = L.T("Preview.QuickProjection");
        else if (_readyStatus is not null)
        {
            StatusText = _readyStatus();
        }

        if (_resultTitleKey is { } key)
        {
            ResultPreviewTitle = L.T(key);
        }
    }

    internal void UpdateMode(bool clearResult)
    {
        RaiseProjectionMode();
        HasFileRegionOverlay = false;
        _readyStatus = null;
        _livePreviewFailure = null;
        // The inspector is a lens over both families; every mode change routes through here, so
        // this is where it is re-pointed.
        Inspector.SetFamily(SelectedFamily);
        string discName = DiscFamilyLabel;
        string inputName = IsCalibrationPreview
            ? L.F($"{discName} 源图片")
            : SelectedFamily switch
            {
                OpticalDiscFamily.Dvd => L.T("生成的 DVD ISO"),
                OpticalDiscFamily.BluRay => L.T("生成的蓝光 ISO"),
                _ => L.T("生成的 CD 音轨或 ISO"),
            };
        ResultPreviewTitle = L.F($"预览 - {discName}");
        ResultPreviewPlaceholderText = L.F($"请先选择 {inputName}。");
        StatusText = L.F($"等待 {inputName}");
        _resultTitleKey = null;
        RaiseEmptyStateAction();

        if (!clearResult)
        {
            return;
        }

        ClearResult();
    }

    /// <summary>Drops the rendered picture, its legend, its export source and its temporary
    /// file. Every failed refresh routes through here first: a stale picture under an error
    /// line claims the disc still carries what the previous run produced.</summary>
    private void ClearResult()
    {
        _isLivePreviewReady = false;
        _showingDraft = false;
        HasFileRegionOverlay = false;
        PreviewGeometry = default;
        ResultImage = null;
        HasResultImage = false;
        ResultPreviewPath = string.Empty;
        _downloadablePreview = false;
        _readyStatus = null;
        _livePreviewFailure = null;
        DownloadPreviewCommand.NotifyCanExecuteChanged();
        string? previousPath = _lastLivePreviewPath;
        _lastLivePreviewPath = null;
        TempFiles.TryDeleteTemporaryFile(previousPath);
    }

    private void SetReadyStatus(Func<string> compose)
    {
        _readyStatus = compose;
        StatusText = compose();
    }

    private void SetLivePreviewFailure(Exception exception)
    {
        ClearResult();
        _livePreviewFailure = exception.Message;
        StatusText = L.F($"实时预览失败：{exception.Message}");
        ResultPreviewPlaceholderText = StatusText;
    }

    private void ReportPreviewFailure(int revision, CancellationToken cancellationToken,
        Exception exception, Func<string> formatLog)
    {
        if (_windowClosed || cancellationToken.IsCancellationRequested || revision != _livePreviewRevision)
        {
            return;
        }

        SetLivePreviewFailure(exception);
        _shell.AppendLog(formatLog());
        ToastPreviewFailureOnce(exception.Message, ToastKind.Warning);
    }

    /// <summary>The failure also lands on the monitor card's status line, which a user
    /// watching the picture misses; the toast makes it loud. A new message may toast
    /// again — a success resets the dedupe so an intermittent breakage stays visible.</summary>
    private void ToastPreviewFailureOnce(string message, ToastKind kind)
    {
        if (_toastedPreviewFailure == message)
        {
            return;
        }

        _toastedPreviewFailure = message;
        _shell.ShowToast(L.T("实时预览失败"), message, kind);
    }

    /// <summary>An input problem detected before rendering starts (missing artifact, invalid
    /// geometry). It clears the picture exactly like a thrown failure, but the message is not
    /// kept for a language switch: it names the missing input rather than a broken pipeline.</summary>
    private void SetLivePreviewUnavailable(string message)
    {
        ClearResult();
        StatusText = message;
        ResultPreviewPlaceholderText = message;
    }

    internal void Schedule(bool immediate = false)
    {
        HasFileRegionOverlay = false;
        _readyStatus = null;
        _livePreviewFailure = null;
        if (!_shell.IsWindowLoaded || _windowClosed)
        {
            return;
        }

        InvalidateRefresh();
        if (IsCalibrationPreview && _shell.CurrentWorkspace != Workspace.Preview)
            return;
        if (immediate && IsCalibrationPreview)
        {
            if (!HasResultImage)
            {
                ResultPreviewPlaceholderText = L.T("正在生成图片预览…");
                if (_shell.Design.IsPreparingFirstPreview)
                {
                    // A project can be opened straight into Preview. Publishing
                    // its first composite restarts us immediately. Keep the timer
                    // as a fallback if the source fails or all layers disappear.
                    StatusText = ResultPreviewPlaceholderText;
                    RaiseEmptyStateAction();
                    _livePreviewTimer.Start();
                    return;
                }
            }
            _ = RefreshAsync();
            return;
        }

        StatusText = L.T("参数已变化，准备刷新…");
        _livePreviewTimer.Start();
    }

    internal void OnPreviewHidden()
    {
        if (IsCalibrationPreview)
            InvalidateRefresh();
    }

    private void InvalidateRefresh()
    {
        _livePreviewTimer.Stop();
        _livePreviewRefreshPending = false;
        _livePreviewRevision++;
        _livePreviewCancellation?.Cancel();
        _isLivePreviewReady = false;
        if (_showingDraft)
            ClearResult();
    }

    internal void RefreshNow()
    {
        if (_windowClosed)
        {
            return;
        }

        HasFileRegionOverlay = false;
        _readyStatus = null;
        _livePreviewFailure = null;
        InvalidateRefresh();
        _ = RefreshAsync();
    }

    internal Task WaitForPendingRefreshesAsync() => _inFlightRefreshes.WaitForAllAsync();

    private Task RefreshAsync() => _inFlightRefreshes.Track(RefreshCoreAsync());

    private async Task RefreshCoreAsync()
    {
        if (_windowClosed)
        {
            return;
        }

        if (_livePreviewRefreshRunning)
        {
            _livePreviewRefreshPending = true;
            return;
        }

        _livePreviewRefreshRunning = true;
        try
        {
            do
            {
                if (_windowClosed)
                {
                    return;
                }

                HasFileRegionOverlay = false;
                _readyStatus = null;
                _livePreviewFailure = null;
                _livePreviewRefreshPending = false;
                int revision = _livePreviewRevision;
                switch (SelectedFamily)
                {
                    case OpticalDiscFamily.Dvd:
                        await RefreshDvdAsync(revision);
                        break;
                    case OpticalDiscFamily.BluRay:
                        await RefreshBluRayAsync(revision);
                        break;
                    default:
                        await RefreshCdAsync(revision);
                        break;
                }

                // A new request sets the pending flag when its debounce expires.
                // Cancellation on navigation alone must not launch another render.
            }
            while (_livePreviewRefreshPending && _shell.IsWindowLoaded && !_windowClosed);
        }
        finally
        {
            _livePreviewRefreshRunning = false;
        }
    }

    private async Task RefreshCdAsync(int revision)
    {
        _livePreviewCancellation?.Cancel();
        _livePreviewCancellation?.Dispose();
        CancellationTokenSource cancellation = new();
        _livePreviewCancellation = cancellation;

        if (IsCdRgbkDesignPreview)
        {
            await RefreshRgbkDesignAsync(revision, cancellation.Token, cd: true);
        }
        else if (IsCalibrationPreview)
        {
            await RefreshCdCalibrationAsync(revision, cancellation.Token);
        }
        else
        {
            await RefreshCdReadbackAsync(revision, cancellation.Token);
        }
    }

    /// <summary>Read-back simulation: undo the generation's delay interleave, then map the
    /// logical bytes onto the spiral described by the calibration geometry.</summary>
    private async Task RefreshCdReadbackAsync(int revision, CancellationToken cancellationToken)
    {
        string track = _state.CdTrackPath.Trim();
        if (track.Length > 0 && CdTrackMetadata.TryLoad(track) is { IsRgbk: true })
        {
            SetLivePreviewUnavailable(L.Format("Preview.ColorArtworkReadbackUnavailable", L.T("Xaml.DesignProjection")));
            return;
        }

        if (!TryReadCdSettings(
                out string trackPath,
                out CdDiscParameters parameters,
                out int outputSize,
                out int samplesPerSector,
                out string message))
        {
            SetLivePreviewUnavailable(message);
            return;
        }

        bool deinterleave = _state.CdInterleave;
        bool dataImage = Path.GetExtension(trackPath).Equals(".iso", StringComparison.OrdinalIgnoreCase);
        string? outputPath = null;
        StatusText = L.F($"正在刷新 {outputSize} px 实时预览…");
        bool keepOutput = false;
        try
        {
            outputPath = TempFiles.GetCacheFilePath($"cd-live-preview-{revision}.png");
            CdDataImageMetadata? metadata = dataImage ? CdDataImageMetadata.TryLoad(trackPath) : null;
            if (metadata is not null)
            {
                parameters = metadata.Parameters with
                {
                    InnerRadiusMm = parameters.InnerRadiusMm,
                    OuterRadiusMm = parameters.OuterRadiusMm,
                    Sectors = parameters.Sectors,
                };
            }
            bool overlay = metadata is not null && metadata.Parameters.Sectors == parameters.Sectors;
            await StaWorker.RunAsync(() =>
            {
                if (dataImage)
                {
                    CdDataImageGenerator.PreviewTrack(trackPath, outputPath, parameters,
                        outputSize, 2048 / samplesPerSector, cancellationToken);
                    if (overlay)
                        FileRegionPreviewOverlay.ApplyCd(outputPath, parameters,
                            metadata!.DrawingStartLba, metadata.DrawingEndLbaExclusive, cancellationToken);
                }
                else
                {
                    CdTrackGenerator.PreviewTrack(
                        trackPath, outputPath, parameters, outputSize,
                        CdDiscParameters.BytesPerSector / samplesPerSector, deinterleave, cancellationToken);
                }
                return 0;
            });
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != _livePreviewRevision)
            {
                return;
            }

            if (!PublishPreview(outputPath, trackPath, "预览 - CD", DiscPreviewGeometry.From(parameters), overlay))
                return;
            keepOutput = true;
            SetReadyStatus(() => L.F($"已实时更新 · 读回模拟 · {(dataImage ? L.T("CD 数据盘") : deinterleave ? L.T("逆交织") : L.T("纯音轨"))}")
                + L.F($" · {outputSize} px · 每扇区 {samplesPerSector} 个采样"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => L.F($"[{DateTime.Now:HH:mm:ss}] 实时预览失败：{exception}\n"));
        }
        finally
        {
            if (!keepOutput)
            {
                TempFiles.TryDeleteTemporaryFile(outputPath);
            }
        }
    }

    /// <summary>Calibration projection: the source picture is sampled where the generated
    /// geometry puts it and drawn where the measured geometry reads it. Only the source image
    /// is read, so a refresh costs the picture's size rather than the track's.</summary>
    private async Task RefreshCdCalibrationAsync(int revision, CancellationToken cancellationToken)
    {
        if (!TryReadCdWarpSettings(
                out string imagePath,
                out CdDiscParameters generated,
                out CdDiscParameters actual,
                out int outputSize,
                out int samplesPerSector,
                out ToneProfile tone,
                out string message))
        {
            SetLivePreviewUnavailable(message);
            return;
        }

        StatusText = L.F($"正在刷新 {outputSize} px 标定预览…");
        try
        {
            string dataDirectory = _state.CdDataDirectory.Trim();
            string volumeLabel = dataDirectory.Length > 0
                ? _state.ResolveVolumeLabel(OpticalDiscFamily.CompactDisc)
                : string.Empty;
            bool filesAtOuterRing = _state.CdFilesAtOuterRing;
            // The two passes use the same layout, even if the folder changes mid-render.
            Lazy<CdDataLayoutPlan?> plan = new(() => dataDirectory.Length > 0
                ? CdDataImageGenerator.PrepareLayout(dataDirectory, generated, volumeLabel, filesAtOuterRing)
                : null);

            void Render(ProjectionPass pass)
            {
                int samples = pass.Draft ? Math.Min(samplesPerSector, 32) : samplesPerSector;
                CdDataLayoutPlan? layout = plan.Value;
                pass.Token.ThrowIfCancellationRequested();
                if (layout is not null)
                {
                    CdDataImageGenerator.PreviewWarp(pass.Artwork, pass.Path, generated, actual,
                        pass.Size, samples, tone, layout, pass.Token);
                    FileRegionPreviewOverlay.ApplyCd(pass.Path, actual,
                        layout.DrawingStartLba, layout.DrawingEndLbaExclusive, pass.Token);
                }
                else
                {
                    CdTrackGenerator.PreviewWarp(pass.Artwork, pass.Path, generated, actual,
                        pass.Size, samples, tone, pass.Token);
                }
            }

            await RenderProjectionAsync(revision, cancellationToken, imagePath, "cd-live-warp", outputSize,
                DiscPreviewGeometry.From(actual), dataDirectory.Length > 0, "预览 - CD", Render,
                () => L.F($"已实时更新 · 标定预览 · 灰度 {tone.Levels} 级")
                + L.F($" · 抖动 {tone.DitherStrength * 100:0}% · {outputSize} px")
                + L.F($" · 每扇区 {samplesPerSector} 个采样"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => L.F($"[{DateTime.Now:HH:mm:ss}] 实时预览失败：{exception}\n"));
        }
    }

    private async Task RefreshDvdAsync(int revision)
    {
        _livePreviewCancellation?.Cancel();
        _livePreviewCancellation?.Dispose();
        CancellationTokenSource cancellation = new();
        _livePreviewCancellation = cancellation;

        if (IsDvdRgbkDesignPreview)
        {
            await RefreshRgbkDesignAsync(revision, cancellation.Token, cd: false);
        }
        else if (IsCalibrationPreview)
        {
            await RefreshDvdCalibrationAsync(revision, cancellation.Token);
        }
        else
        {
            await RefreshDvdReadbackAsync(revision, cancellation.Token);
        }
    }

    /// <summary>Read-back simulation: the solver classifies the generated ISO's payload
    /// bytes and splats them under the measured disc geometry.</summary>
    private async Task RefreshDvdReadbackAsync(int revision, CancellationToken cancellationToken)
    {
        string artifact = _state.DvdIsoPath.Trim();
        DvdImageMetadata? metadata = DvdImageMetadata.TryLoad(artifact);
        if (metadata is { IsRgbk: true })
        {
            SetLivePreviewUnavailable(L.Format("Preview.ColorArtworkReadbackUnavailable", L.T("Xaml.DesignProjection")));
            return;
        }

        string? outputPath = null;
        if (!TryBuildDvdReadbackOptions(
                out string isoPath,
                out IsoReadbackOptions options,
                out string message))
        {
            SetLivePreviewUnavailable(message);
            return;
        }

        int outputSize = options.PreviewSize;
        int samplesPerSector = options.SamplesPerSector;
        StatusText = L.F($"正在刷新 {outputSize} px DVD 实时预览…");
        bool keepOutput = false;
        try
        {
            outputPath = TempFiles.GetCacheFilePath($"dvd-live-preview-{revision}.png");
            DvdStreamingOptions actual = ReadDvdPreviewGeometry(calibration: false);
            bool overlay = metadata is { HasFileSystem: true };
            await StaWorker.RunAsync(() =>
            {
                var range = IsoReadbackRenderer.ReadDrawingRange(isoPath, options.TotalSectors);
                IsoReadbackRenderer.Render(isoPath, outputPath,
                    options with { StartLba = range.StartLba, FillSectors = range.FillSectors }, cancellationToken);
                if (overlay)
                    FileRegionPreviewOverlay.ApplyDvd(outputPath, actual,
                        metadata!.DrawingStartLba, metadata.DrawingEndLbaExclusive, cancellationToken);
                return 0;
            });

            cancellationToken.ThrowIfCancellationRequested();
            if (revision != _livePreviewRevision)
            {
                return;
            }

            if (!PublishPreview(outputPath, isoPath, "预览 - DVD", DiscPreviewGeometry.From(actual), overlay))
                return;
            keepOutput = true;
            SetReadyStatus(() => L.F($"已实时更新 · 读回模拟 · CW · {outputSize} px · 每扇区 {samplesPerSector} 个采样"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => JobDiagnostics.FormatLog($"DVD preview · {options}", exception));
        }
        finally
        {
            if (!keepOutput)
            {
                TempFiles.TryDeleteTemporaryFile(outputPath);
            }
        }
    }

    private void RaiseProjectionMode()
    {
        OnPropertyChanged(nameof(IsCdRgbkDesignPreview));
        OnPropertyChanged(nameof(IsDvdRgbkDesignPreview));
        OnPropertyChanged(nameof(IsBluRayDiffractionDesignPreview));
        OnPropertyChanged(nameof(IsColorArtworkDesignPreview));
        OnPropertyChanged(nameof(ColorArtworkDesignHint));
        OnPropertyChanged(nameof(ShowProjectionAdvancedOptions));
    }

    private static string ColorArtworkModelHint(OpticalDiscFamily family) => family switch
    {
        OpticalDiscFamily.CompactDisc => L.Format("Preview.CdColorArtworkModelHint", CdRgbkProject.ViewingHint),
        OpticalDiscFamily.Dvd => L.Format("Preview.ColorArtworkModelHint", DvdRgbkProject.ViewingHint),
        _ => L.Format("Preview.ColorArtworkModelHint", L.T("ColorArtwork.BdViewingHint")),
    };

    private async Task RefreshRgbkDesignAsync(int revision, CancellationToken cancellationToken, bool cd)
    {
        string imagePath = (cd ? _state.CdImagePath : _state.DvdImagePath).Trim();
        if (imagePath.Length == 0 || !_shell.Design.PreviewSource(imagePath).Exists)
        {
            SetLivePreviewUnavailable(L.T("请先在设计页导入图片，合成图会自动填入。"));
            return;
        }

        try
        {
            int outputSize = Math.Clamp(ParameterParser.ParsePositiveInt(cd ? _state.CdPreviewSize : _state.DvdPreviewSize,
                L.T("预览尺寸")), 256, MaximumPreviewSize);
            Action<ProjectionPass> render;
            DiscPreviewGeometry geometry;
            bool hasFileOverlay = false;
            if (cd)
            {
                if (!CdRgbkProject.IsAvailable(_shell.CurrentProject, _state))
                {
                    SetLivePreviewUnavailable(CdRgbkProject.UnavailableReason(_state));
                    return;
                }
                CdDiscParameters options = CdRgbkProject.ReadOptions(_shell.CurrentProject, _state);
                geometry = new(options.OuterRadiusMm, CdRgbkStreamingGenerator.GetArtworkFitRadiusMm(options));
                render = pass => CdRgbkStreamingGenerator.RenderPreview(pass.Artwork, pass.Path, options,
                    pass.Size, pass.Token);
            }
            else
            {
                if (!DvdRgbkProject.IsAvailable(_shell.CurrentProject, _state))
                {
                    SetLivePreviewUnavailable(L.T("DvdRgbk.ProjectRequired"));
                    return;
                }
                DvdStreamingOptions options = DvdRgbkProject.ReadOptions(_shell.CurrentProject, _state);
                geometry = DiscPreviewGeometry.From(options);
                DvdHybridStreamingPlan? plan = DvdRgbkProject.PrepareHybrid(options, _state);
                hasFileOverlay = plan is not null;
                render = pass =>
                {
                    if (plan is null)
                        DvdRgbkStreamingGenerator.RenderPreview(pass.Artwork, pass.Path, options,
                            pass.Size, pass.Token);
                    else
                    {
                        DvdRgbkStreamingGenerator.RenderHybridPreview(pass.Artwork, pass.Path,
                            options, plan, pass.Size, pass.Token);
                        FileRegionPreviewOverlay.ApplyDvd(pass.Path, options, plan.DrawingStartLba, plan.DrawingEndLbaExclusive,
                            pass.Token);
                    }
                };
            }

            StatusText = L.T("Preview.ColorArtworkRendering");
            await RenderProjectionAsync(revision, cancellationToken, imagePath,
                cd ? "cd-live-rgbk-preview" : "dvd-live-rgbk-preview", outputSize,
                geometry, hasFileOverlay, "Preview.ColorArtworkTitle", render,
                () => ColorArtworkModelHint(cd ? OpticalDiscFamily.CompactDisc : OpticalDiscFamily.Dvd));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => JobDiagnostics.FormatLog((cd ? "CD" : "DVD") + " RGBK preview · " + imagePath, exception));
        }
    }

    /// <summary>Calibration projection: the solver renders the source picture at the
    /// generated radii and projects it onto the measured ones.</summary>
    private async Task RefreshDvdCalibrationAsync(int revision, CancellationToken cancellationToken)
    {
        if (!TryBuildDvdCalibrationOptions(
                out string imagePath,
                out CalibrationPreviewOptions options,
                out DvdHybridStreamingPlan? filePlan,
                out string message))
        {
            SetLivePreviewUnavailable(message);
            return;
        }

        int outputSize = options.PreviewSize;
        int samplesPerSector = options.SamplesPerSector;
        StatusText = L.F($"正在刷新 {outputSize} px DVD 标定预览…");
        try
        {
            DvdStreamingOptions actual = ReadDvdPreviewGeometry(calibration: true);
            void Render(ProjectionPass pass)
            {
                var settings = pass.Draft
                    ? options with { PreviewSize = pass.Size, SamplesPerSector = Math.Min(samplesPerSector, 4) }
                    : options;
                CalibrationPreviewRenderer.Render(pass.Artwork, pass.Path, settings, pass.Token);
                if (filePlan is not null)
                    FileRegionPreviewOverlay.ApplyDvd(pass.Path, actual,
                        filePlan.DrawingStartLba, filePlan.DrawingEndLbaExclusive, pass.Token);
            }

            await RenderProjectionAsync(revision, cancellationToken, imagePath, "dvd-live-warp", outputSize,
                DiscPreviewGeometry.From(actual), filePlan is not null, "预览 - DVD", Render,
                () => L.F($"已实时更新 · 标定预览 · CW · 抖动 {_state.DvdTone.DitherStrength * 100:0}%")
                + L.F($" · {outputSize} px · 每扇区 {samplesPerSector} 个采样"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => JobDiagnostics.FormatLog($"DVD preview · {options}", exception));
        }
    }

    private async Task RefreshBluRayAsync(int revision)
    {
        _livePreviewCancellation?.Cancel();
        _livePreviewCancellation?.Dispose();
        CancellationTokenSource cancellation = new();
        _livePreviewCancellation = cancellation;

        if (IsCalibrationPreview)
        {
            await RefreshBluRayProjectionAsync(revision, cancellation.Token);
        }
        else
        {
            await RefreshBluRayReadbackAsync(revision, cancellation.Token);
        }
    }

    /// <summary>Design projection: the source picture is quantized once by the tone profile,
    /// laid out at the generated geometry and projected onto the measured one. Polarity is
    /// part of the generation model, so this side of the preview applies it.</summary>
    private async Task RefreshBluRayProjectionAsync(int revision, CancellationToken cancellationToken)
    {
        string imagePath = _state.BdImagePath.Trim();
        if (imagePath.Length == 0 || !_shell.Design.PreviewSource(imagePath).Exists)
        {
            string message = imagePath.Length == 0
                ? L.T("请先在设计页导入图片，合成图会自动填入。")
                : L.T("蓝光源图片不存在。");
            SetLivePreviewUnavailable(message);
            return;
        }

        bool diffraction = IsBluRayDiffractionDesignPreview;
        BluRayDiscParameters generated, actual;
        int outputSize;
        ToneProfile tone;
        bool invert;
        double imageOuterRadiusMm;
        BluRayIsoPlan plan;
        try
        {
            generated = diffraction ? BluRayDiffractionProject.ReadParameters(_state)
                : ReadBluRayDisc(_state.BdTotalSectors, _state.BdInnerRadius, _state.BdOuterRadius,
                _state.BdPitchLinear, _state.BdPitchQuadratic, _state.BdPitchCubic);
            actual = diffraction ? generated : ReadBluRayDisc(_state.BdTotalSectors,
                _state.BdActualInnerRadius, _state.BdActualOuterRadius,
                _state.BdActualPitchLinear, _state.BdActualPitchQuadratic, _state.BdActualPitchCubic);
            outputSize = Math.Clamp(
                ParameterParser.ParsePositiveInt(_state.BdPreviewSize, L.T("预览尺寸")), 64, MaximumPreviewSize);
            tone = _state.BluRayTone;
            invert = _state.BdInvertMapping;
            plan = diffraction ? BluRayDiffractionProject.PrepareDrawing(_state, generated)
                : PrepareBluRayProjectionPlan(generated);
            imageOuterRadiusMm = diffraction ? BluRayDiffractionProject.ReadImageOuterRadius(_state, generated)
                : generated.OutputOuterRadiusMm;
        }
        catch (Exception exception) when (exception is FormatException
                                              or OverflowException
                                              or ArgumentException
                                              or InvalidOperationException
                                              or IOException
                                              or UnauthorizedAccessException)
        {
            SetLivePreviewUnavailable(exception.Message);
            return;
        }

        StatusText = diffraction ? L.T("Preview.ColorArtworkRendering") : L.F($"正在刷新 {outputSize} px 蓝光设计投影…");
        try
        {
            void Render(ProjectionPass pass)
            {
                if (diffraction)
                    BluRayPreviewRenderer.RenderDiffractionProjection(pass.Artwork, pass.Path, plan,
                        imageOuterRadiusMm, pass.Size, pass.Token);
                else
                    BluRayPreviewRenderer.RenderCalibration(pass.Artwork, pass.Path, generated, actual,
                        plan.DrawingStartSector, plan.DrawingEndSectorExclusive, pass.Size, invert, pass.Token, tone);
                if (plan.HasFileSystem)
                    FileRegionPreviewOverlay.ApplyBluRay(pass.Path, actual,
                        plan.DrawingStartSector, plan.DrawingEndSectorExclusive, pass.Token);
            }

            await RenderProjectionAsync(revision, cancellationToken, imagePath, "bd-live-projection", outputSize,
                DiscPreviewGeometry.From(actual), plan.HasFileSystem,
                diffraction ? "Preview.ColorArtworkTitle" : "预览 - BD", Render,
                diffraction ? () => ColorArtworkModelHint(OpticalDiscFamily.BluRay)
                : () => L.F($"已实时更新 · 设计投影 · 3T/6T 类别图")
                + $" · {(invert ? L.T("反转 3T/6T") : L.T("标准 3T/6T"))}"
                + $" · {(tone.SrgbLinearization ? L.T("sRGB 线性化 · ") : string.Empty)}{outputSize} px");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => L.F($"[{DateTime.Now:HH:mm:ss}] 蓝光实时预览失败：{exception}\n"));
        }
    }

    /// <summary>Finished-artifact read-back: classify the ISO's payload bytes as AA/44 and
    /// splat them under the measured geometry. Polarity is not applied again: the preview
    /// shows the bytes on the disc, which is a 3T/6T class map rather than reflectance.</summary>
    private async Task RefreshBluRayReadbackAsync(int revision, CancellationToken cancellationToken)
    {
        string isoPath = _state.BdIsoPath.Trim();
        if (isoPath.Length == 0 || !File.Exists(isoPath))
        {
            string message = isoPath.Length == 0
                ? L.T("请先选择生成的蓝光 ISO（导出页生成后自动填入）。")
                : L.T("蓝光 ISO 文件不存在。");
            SetLivePreviewUnavailable(message);
            return;
        }
        BluRayIsoMetadata? metadata = BluRayIsoMetadata.TryLoad(isoPath);
        if (metadata is { IsDiffraction: true })
        {
            SetLivePreviewUnavailable(L.Format("Preview.ColorArtworkReadbackUnavailable", L.T("Xaml.DesignProjection")));
            return;
        }
        BluRayDiscParameters actual;
        int outputSize;
        try
        {
            actual = ReadBluRayDisc(_state.BdTotalSectors,
                _state.BdActualInnerRadius, _state.BdActualOuterRadius,
                _state.BdActualPitchLinear, _state.BdActualPitchQuadratic, _state.BdActualPitchCubic);
            outputSize = Math.Clamp(
                ParameterParser.ParsePositiveInt(_state.BdPreviewSize, L.T("预览尺寸")), 64, MaximumPreviewSize);
        }
        catch (Exception exception) when (exception is FormatException
                                              or OverflowException
                                              or ArgumentException)
        {
            SetLivePreviewUnavailable(exception.Message);
            return;
        }

        string? outputPath = null;
        StatusText = L.F($"正在刷新 {outputSize} px 蓝光成品读回…");
        bool keepOutput = false;
        try
        {
            outputPath = TempFiles.GetCacheFilePath($"bd-live-readback-{revision}.png");
            bool overlay = metadata?.UdfTimestamp is not null;
            await StaWorker.RunAsync(() =>
            {
                BluRayPreviewRenderer.RenderReadback(
                    isoPath, outputPath, actual, outputSize, cancellationToken,
                    metadata?.DrawingStartSector ?? 0, metadata?.DrawingEndSectorExclusive);
                if (overlay)
                    FileRegionPreviewOverlay.ApplyBluRay(outputPath, actual,
                        metadata!.DrawingStartSector, metadata.DrawingEndSectorExclusive, cancellationToken);
                return 0;
            });
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != _livePreviewRevision)
            {
                return;
            }

            if (!PublishPreview(outputPath, isoPath, "预览 - BD", DiscPreviewGeometry.From(actual), overlay))
                return;
            keepOutput = true;
            SetReadyStatus(() => L.F($"已实时更新 · 成品读回 · 3T/6T 类别图（非反射亮度） · {outputSize} px"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ReportPreviewFailure(revision, cancellationToken, exception,
                () => L.F($"[{DateTime.Now:HH:mm:ss}] 蓝光成品读回失败：{exception}\n"));
        }
        finally
        {
            if (!keepOutput)
            {
                TempFiles.TryDeleteTemporaryFile(outputPath);
            }
        }
    }

    /// <summary>Project projection always follows the current folder and placement. A
    /// sidecar range belongs to its finished ISO and must not override later edits.</summary>
    internal BluRayIsoPlan PrepareBluRayProjectionPlan(BluRayDiscParameters generated)
    {
        string dataDirectory = _state.BdDataDirectory.Trim();
        return BluRayIsoGenerator.PrepareDrawing(generated,
            dataDirectory.Length == 0 ? null : dataDirectory,
            _state.ResolveVolumeLabel(OpticalDiscFamily.BluRay),
            filesAtOuterRing: dataDirectory.Length > 0 && _state.BdFilesAtOuterRing);
    }

    private DvdStreamingOptions ReadDvdPreviewGeometry(bool calibration)
    {
        uint sectors = checked((uint)ParameterParser.ParsePositiveLong(_state.DvdTotalSectors, L.T("总扇区数")));
        DvdStreamingOptions options = new(sectors,
            ParameterParser.ParsePositiveDouble(calibration ? _state.DvdActualInnerRadius : _state.DvdInnerRadius, L.T("内半径")),
            ParameterParser.ParsePositiveDouble(calibration ? _state.DvdActualOuterRadius : _state.DvdOuterRadius, L.T("外半径")),
            PitchLinear: ParameterParser.ParseDouble(calibration ? _state.DvdActualPitchLinear : _state.DvdPitchLinear, L.T("相对一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(calibration ? _state.DvdActualPitchQuadratic : _state.DvdPitchQuadratic, L.T("相对二次项")),
            PitchCubic: ParameterParser.ParseDouble(calibration ? _state.DvdActualPitchCubic : _state.DvdPitchCubic, L.T("相对三次项")),
            UsableSectors: checked((uint)_state.GetUsableSectors(OpticalDiscFamily.Dvd)));
        options.Validate();
        return options;
    }

    private BluRayDiscParameters ReadBluRayDisc(
        string sectorsText, string innerText, string outerText,
        string pitchLinear, string pitchQuadratic, string pitchCubic)
    {
        long sectors = ParameterParser.ParsePositiveLong(sectorsText, L.T("蓝光总扇区数"));
        if (sectors > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(L.T("蓝光总扇区数"), L.T("总扇区数超出蓝光引擎支持范围。"));
        }

        BluRayDiscParameters disc = new(
            checked((uint)sectors),
            1,
            ParameterParser.ParsePositiveDouble(innerText, L.T("蓝光内半径")),
            ParameterParser.ParsePositiveDouble(outerText, L.T("蓝光外半径")),
            PitchLinear: ParameterParser.ParseDouble(pitchLinear, L.T("相对一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(pitchQuadratic, L.T("相对二次项")),
            PitchCubic: ParameterParser.ParseDouble(pitchCubic, L.T("相对三次项")),
            UsableSectors: checked((uint)_state.GetUsableSectors(OpticalDiscFamily.BluRay)));
        disc.Validate();
        return disc;
    }

    private readonly record struct ProjectionPass(RasterSource Artwork, string Path, int Size,
        bool Draft, CancellationToken Token);

    // Start the shared native render first. If it takes a while and the page is
    // empty, show the same projection of the interaction composite in parallel.
    // Only the final pass can become a downloadable preview.
    private async Task RenderProjectionAsync(int revision, CancellationToken token, string imagePath,
        string prefix, int outputSize, DiscPreviewGeometry geometry, bool overlay, string titleKey,
        Action<ProjectionPass> render, Func<string> readyStatus)
    {
        Task<RasterSource> full = _shell.Design.EnsurePreviewCompositeAsync(imagePath, token);
        using var draft = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!full.IsCompleted && !HasResultImage && _shell.CurrentWorkspace == Workspace.Preview
            && _shell.Design.PreviewSource(imagePath) is { InMemory: true } proxy)
        {
            _ = _inFlightRefreshes.Track(ShowDraftAsync(proxy, draft.Token));
        }

        RasterSource artwork;
        try { artwork = await full; }
        finally { draft.Cancel(); }

        token.ThrowIfCancellationRequested();
        string? output = TempFiles.GetCacheFilePath($"{prefix}-{revision}.png");
        try
        {
            await ProjectAsync(new(artwork, output, outputSize, false, token));
            if (!Current(token))
                return;

            if (!PublishPreview(output, imagePath, titleKey, geometry, overlay))
                return;
            output = null;
            SetReadyStatus(readyStatus);
        }
        finally
        {
            TempFiles.TryDeleteTemporaryFile(output);
        }

        bool Current(CancellationToken stop) =>
            !_windowClosed && revision == _livePreviewRevision && !stop.IsCancellationRequested;

        Task ProjectAsync(ProjectionPass pass) => StaWorker.RunAsync(() =>
        {
            pass.Token.ThrowIfCancellationRequested();
            render(pass);
            return 0;
        });

        async Task ShowDraftAsync(RasterSource source, CancellationToken stop)
        {
            string? path = null;
            try
            {
                // Skip fast cache hits, and never hold up the final pass on a draft.
                await Task.Delay(100, stop);
                if (!Current(stop) || HasResultImage)
                    return;

                path = TempFiles.GetCacheFilePath($"{prefix}-draft-{revision}.png");
                await ProjectAsync(new(source, path, Math.Min(outputSize, 512), true, stop));
                if (!Current(stop) || HasResultImage || _shell.CurrentWorkspace != Workspace.Preview)
                    return;

                _downloadablePreview = false;
                if (ShowResultPreview(path, geometry))
                {
                    _showingDraft = true;
                    HasFileRegionOverlay = overlay;
                    _resultTitleKey = titleKey;
                    ResultPreviewTitle = L.T(titleKey);
                    ResultPreviewPath = Path.GetFileName(imagePath);
                    StatusText = L.T("Preview.QuickProjection");
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                // A speculative failure must not mask the actual render or its diagnostics.
                if (Current(stop))
                    _shell.AppendLog(JobDiagnostics.FormatLog(L.T("Preview.QuickProjection"), ex));
            }
            finally
            {
                TempFiles.TryDeleteTemporaryFile(path);
            }
        }
    }

    /// <summary>Adopts a rendered preview as the canvas content and the export source, and
    /// retires the previous temporary file.</summary>
    private bool PublishPreview(string outputPath, string inputPath, string titleKey,
        DiscPreviewGeometry geometry, bool hasFileRegionOverlay)
    {
        string? previousPath = _lastLivePreviewPath;
        if (!ShowResultPreview(outputPath, geometry))
        {
            SetLivePreviewFailure(new IOException(L.T("图片已生成，但无法在界面中加载。")));
            return false;
        }

        _lastLivePreviewPath = outputPath;
        _showingDraft = false;
        _downloadablePreview = true;
        DownloadPreviewCommand.NotifyCanExecuteChanged();
        HasFileRegionOverlay = hasFileRegionOverlay;
        _isLivePreviewReady = true;
        _resultTitleKey = titleKey;
        ResultPreviewTitle = L.T(titleKey);
        ResultPreviewPath = Path.GetFileName(inputPath);
        // A success re-arms the failure toast: an intermittent breakage must be
        // announced again instead of being silenced by the first notice.
        _toastedPreviewFailure = null;
        TempFiles.TryDeleteTemporaryFile(previousPath);
        return true;
    }

    private bool TryReadCdSettings(
        out string trackPath,
        out CdDiscParameters parameters,
        out int outputSize,
        out int samplesPerSector,
        out string message)
    {
        trackPath = _state.CdTrackPath.Trim();
        parameters = null!;
        outputSize = 0;
        samplesPerSector = 0;
        if (trackPath.Length == 0)
        {
            message = L.T("请先选择生成的 CD 音轨或 ISO（导出页生成后自动填入）。");
            return false;
        }

        if (!File.Exists(trackPath))
        {
            message = L.T("CD 音轨或 ISO 文件不存在。");
            return false;
        }

        try
        {
            long sectors = ParameterParser.ParsePositiveLong(_state.CdSectors, L.T("扇区数"));
            parameters = new CdDiscParameters(
                ParameterParser.ParsePositiveDouble(_state.CdInnerRadius, L.T("内半径")),
                ParameterParser.ParsePositiveDouble(_state.CdOuterRadius, L.T("外半径")),
                sectors,
                PitchLinear: ParameterParser.ParseDouble(_state.CdPitchLinear, L.T("相对一次项")),
                PitchQuadratic: ParameterParser.ParseDouble(_state.CdPitchQuadratic, L.T("相对二次项")),
                PitchCubic: ParameterParser.ParseDouble(_state.CdPitchCubic, L.T("相对三次项")),
                UsableSectors: _state.GetUsableSectors(OpticalDiscFamily.CompactDisc));
            if (!Path.GetExtension(trackPath).Equals(".iso", StringComparison.OrdinalIgnoreCase)
                && CdTrackMetadata.TryLoad(trackPath) is { } metadata)
            {
                // A legacy sidecar's absent limit also records its original preview
                // canvas convention. Keep that distinction after State adopts its count.
                parameters = parameters with
                {
                    LinearVelocityMmPerSecond = metadata.LinearVelocityMmPerSecond,
                    StartAngleRadians = metadata.StartAngleDegrees * Math.PI / 180.0,
                    ImageOuterRadiusMm = metadata.ImageOuterRadiusMm,
                    UsableSectors = metadata.UsableSectors,
                    SourceImageOuterRadiusMm = metadata.SourceImageOuterRadiusMm,
                };
            }
            parameters.Validate();

            int configuredSize = ParameterParser.ParsePositiveInt(_state.CdPreviewSize, L.T("预览尺寸"));
            int configuredSamples = ParameterParser.ParsePositiveInt(_state.CdSamplesPerSector, L.T("每扇区采样"));
            outputSize = Math.Clamp(configuredSize, 256, MaximumPreviewSize);
            samplesPerSector = Math.Clamp(configuredSamples, 1, 32);

            message = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException)
        {
            message = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Calibration variables of the CD projection. Both parameter sets share the program's
    /// sector count; velocity, start angle and the image outer radius stay the physical
    /// constants of the scheme, as in the read-back path.
    /// </summary>
    private bool TryReadCdWarpSettings(
        out string imagePath,
        out CdDiscParameters generated,
        out CdDiscParameters actual,
        out int outputSize,
        out int samplesPerSector,
        out ToneProfile tone,
        out string message)
    {
        imagePath = _state.CdImagePath.Trim();
        generated = null!;
        actual = null!;
        outputSize = 0;
        samplesPerSector = 0;
        tone = _state.Tone;
        if (imagePath.Length == 0)
        {
            message = L.T("请先在设计页导入图片，合成图会自动填入。");
            return false;
        }

        if (!_shell.Design.PreviewSource(imagePath).Exists)
        {
            message = L.T("CD 源图片不存在。");
            return false;
        }

        try
        {
            long sectors = ParameterParser.ParsePositiveLong(_state.CdSectors, L.T("扇区数"));
            generated = new CdDiscParameters(
                ParameterParser.ParsePositiveDouble(_state.CdInnerRadius, L.T("生成内半径")),
                ParameterParser.ParsePositiveDouble(_state.CdOuterRadius, L.T("生成外半径")),
                sectors,
                PitchLinear: ParameterParser.ParseDouble(_state.CdPitchLinear, L.T("相对一次项")),
                PitchQuadratic: ParameterParser.ParseDouble(_state.CdPitchQuadratic, L.T("相对二次项")),
                PitchCubic: ParameterParser.ParseDouble(_state.CdPitchCubic, L.T("相对三次项")),
                UsableSectors: _state.GetUsableSectors(OpticalDiscFamily.CompactDisc));
            actual = new CdDiscParameters(
                ParameterParser.ParsePositiveDouble(_state.CdActualInnerRadius, L.T("实测内半径")),
                ParameterParser.ParsePositiveDouble(_state.CdActualOuterRadius, L.T("实测外半径")),
                sectors,
                PitchLinear: ParameterParser.ParseDouble(_state.CdActualPitchLinear, L.T("相对一次项")),
                PitchQuadratic: ParameterParser.ParseDouble(_state.CdActualPitchQuadratic, L.T("相对二次项")),
                PitchCubic: ParameterParser.ParseDouble(_state.CdActualPitchCubic, L.T("相对三次项")),
                UsableSectors: _state.GetUsableSectors(OpticalDiscFamily.CompactDisc));
            generated.Validate();
            actual.Validate();

            int configuredSize = ParameterParser.ParsePositiveInt(_state.CdPreviewSize, L.T("预览尺寸"));
            int configuredSamples = ParameterParser.ParsePositiveInt(_state.CdSamplesPerSector, L.T("每扇区采样"));
            outputSize = Math.Clamp(configuredSize, 256, MaximumPreviewSize);
            samplesPerSector = Math.Clamp(configuredSamples, 1, 32);

            message = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException)
        {
            message = exception.Message;
            return false;
        }
    }

    private bool TryBuildDvdReadbackOptions(
        out string isoPath,
        out IsoReadbackOptions options,
        out string message)
    {
        isoPath = _state.DvdIsoPath.Trim();
        options = null!;
        if (isoPath.Length == 0)
        {
            message = L.T("请先选择生成的 DVD ISO（导出页生成后自动填入）。");
            return false;
        }

        if (!File.Exists(isoPath))
        {
            message = L.T("DVD ISO 文件不存在。");
            return false;
        }

        try
        {
            long totalSectorsValue = ParameterParser.ParsePositiveLong(_state.DvdTotalSectors, L.T("总扇区数"));
            if (totalSectorsValue > uint.MaxValue)
            {
                throw new ArgumentOutOfRangeException(L.T("总扇区数"), L.T("总扇区数超出 DVD 引擎支持范围。"));
            }

            double innerRadius = ParameterParser.ParsePositiveDouble(_state.DvdInnerRadius, L.T("内半径"));
            double outerRadius = ParameterParser.ParsePositiveDouble(_state.DvdOuterRadius, L.T("外半径"));
            if (innerRadius >= outerRadius)
            {
                throw new ArgumentOutOfRangeException(L.T("半径"), L.T("内半径必须小于外半径。"));
            }

            int outputSize = Math.Clamp(
                ParameterParser.ParsePositiveInt(_state.DvdPreviewSize, L.T("预览尺寸")),
                256,
                MaximumPreviewSize);
            int samplesPerSector = Math.Clamp(
                ParameterParser.ParsePositiveInt(_state.DvdSamplesPerSector, L.T("每扇区采样")),
                1,
                16);

            options = new IsoReadbackOptions(
                checked((uint)totalSectorsValue), 0, checked((uint)_state.GetUsableSectors(OpticalDiscFamily.Dvd)), 0x30000,
                innerRadius, outerRadius, DvdStreamingOptions.StandardChannelBitLengthNm, true,
                outputSize, samplesPerSector,
                ParameterParser.ParseDouble(_state.DvdPitchLinear, L.T("相对一次项")),
                ParameterParser.ParseDouble(_state.DvdPitchQuadratic, L.T("相对二次项")),
                ParameterParser.ParseDouble(_state.DvdPitchCubic, L.T("相对三次项")),
                PreviewOuterRadiusMm: ReadDvdPreviewGeometry(false).OutputOuterRadiusMm);
            message = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException)
        {
            message = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Calibration variables of the DVD projection. Unlike the read-back path, the request
    /// carries both radii pairs: the solver lays the picture out at the generated radii and
    /// projects it onto the measured ones. Channel bit (133.3 nm) and start angle (0°) stay
    /// the physical constants of the scheme.
    /// </summary>
    private bool TryBuildDvdCalibrationOptions(
        out string imagePath,
        out CalibrationPreviewOptions options,
        out DvdHybridStreamingPlan? filePlan,
        out string message)
    {
        imagePath = _state.DvdImagePath.Trim();
        options = null!;
        filePlan = null;
        if (imagePath.Length == 0)
        {
            message = L.T("请先在设计页导入图片，合成图会自动填入。");
            return false;
        }

        if (!_shell.Design.PreviewSource(imagePath).Exists)
        {
            message = L.T("DVD 源图片不存在。");
            return false;
        }

        try
        {
            long totalSectorsValue = ParameterParser.ParsePositiveLong(_state.DvdTotalSectors, L.T("总扇区数"));
            if (totalSectorsValue > uint.MaxValue)
            {
                throw new ArgumentOutOfRangeException(L.T("总扇区数"), L.T("总扇区数超出 DVD 引擎支持范围。"));
            }

            double generatedInner = ParameterParser.ParsePositiveDouble(_state.DvdInnerRadius, L.T("生成内半径"));
            double generatedOuter = ParameterParser.ParsePositiveDouble(_state.DvdOuterRadius, L.T("生成外半径"));
            double actualInner = ParameterParser.ParsePositiveDouble(_state.DvdActualInnerRadius, L.T("实测内半径"));
            double actualOuter = ParameterParser.ParsePositiveDouble(_state.DvdActualOuterRadius, L.T("实测外半径"));
            if (generatedInner >= generatedOuter || actualInner >= actualOuter)
            {
                throw new ArgumentOutOfRangeException(L.T("半径"), L.T("内半径必须小于外半径。"));
            }

            int outputSize = Math.Clamp(
                ParameterParser.ParsePositiveInt(_state.DvdPreviewSize, L.T("预览尺寸")),
                256,
                MaximumPreviewSize);
            int samplesPerSector = Math.Clamp(
                ParameterParser.ParsePositiveInt(_state.DvdSamplesPerSector, L.T("每扇区采样")),
                1,
                16);

            ToneProfile tone = _state.DvdTone;
            uint drawingStart = 0;
            uint drawingSectors = checked((uint)_state.GetUsableSectors(OpticalDiscFamily.Dvd));
            string dataDirectory = _state.DvdDataDirectory.Trim();
            if (dataDirectory.Length > 0)
            {
                DvdStreamingOptions generated = ReadDvdPreviewGeometry(calibration: false);
                filePlan = DvdStreamingGenerator.PrepareHybrid(dataDirectory, generated,
                    _state.ResolveVolumeLabel(OpticalDiscFamily.Dvd),
                    filesAtOuterRing: _state.DvdFilesAtOuterRing);
                drawingStart = filePlan.DrawingStartLba;
                drawingSectors = filePlan.DrawingSectors;
            }
            options = new CalibrationPreviewOptions(
                checked((uint)totalSectorsValue), drawingStart, drawingSectors,
                generatedInner, generatedOuter, actualInner, actualOuter,
                DvdStreamingOptions.StandardChannelBitLengthNm, true, 128, 1, outputSize, samplesPerSector,
                ParameterParser.ParseDouble(_state.DvdPitchLinear, L.T("相对一次项")),
                ParameterParser.ParseDouble(_state.DvdPitchQuadratic, L.T("相对二次项")),
                ParameterParser.ParseDouble(_state.DvdPitchCubic, L.T("相对三次项")),
                ParameterParser.ParseDouble(_state.DvdActualPitchLinear, L.T("相对一次项")),
                ParameterParser.ParseDouble(_state.DvdActualPitchQuadratic, L.T("相对二次项")),
                ParameterParser.ParseDouble(_state.DvdActualPitchCubic, L.T("相对三次项")), tone,
                SourceImageOuterRadiusMm: ReadDvdPreviewGeometry(false).OutputOuterRadiusMm,
                PreviewOuterRadiusMm: ReadDvdPreviewGeometry(true).OutputOuterRadiusMm);
            message = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException
                                              or ArgumentException or IOException or UnauthorizedAccessException)
        {
            _shell.AppendLog(JobDiagnostics.FormatLog("DVD projection parameters · " + imagePath, exception));
            message = exception.Message;
            return false;
        }
    }

    internal void PrepareResultPreview(string outputPath)
    {
        _showingDraft = false;
        HasFileRegionOverlay = false;
        PreviewGeometry = default;
        ResultImage = null;
        HasResultImage = false;
        // The job output replaces the live result, so its completion line must not be
        // restored by a later language switch.
        _readyStatus = null;
        _downloadablePreview = false;
        _resultTitleKey = "输出预览";
        ResultPreviewTitle = L.T("输出预览");
        ResultPreviewPath = string.Empty;
        ResultPreviewPlaceholderText = ShellViewModel.IsPngPath(outputPath)
            ? L.T("正在生成图片预览…")
            : L.T("当前任务生成文件，不包含可视图片预览。");
    }

    internal bool ShowResultPreview(string outputPath, DiscPreviewGeometry geometry = default)
    {
        HasFileRegionOverlay = false;
        if (!ShellViewModel.IsPngPath(outputPath))
        {
            return false;
        }

        try
        {
            using FileStream stream = new(outputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            System.Windows.Media.Imaging.BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            PreviewGeometry = geometry;
            ResultImage = bitmap;
            HasResultImage = true;
            ResultPreviewPath = Path.GetFileName(outputPath);
            return true;
        }
        catch (Exception exception)
        {
            ResultPreviewPlaceholderText = L.T("图片已生成，但无法在界面中加载。");
            _shell.AppendLog(JobDiagnostics.FormatLog(L.T("图片已生成，但无法在界面中加载。") + " · " + outputPath, exception));
            return false;
        }
    }

    internal void OnWindowClosed()
    {
        _windowClosed = true;
        if (_showingDraft)
            ClearResult();
        _livePreviewTimer.Stop();
        _livePreviewRefreshPending = false;
        _livePreviewRevision++;
        _livePreviewCancellation?.Cancel();
        _livePreviewCancellation?.Dispose();
        _livePreviewCancellation = null;
        TempFiles.TryDeleteTemporaryFile(_lastLivePreviewPath);
        _lastLivePreviewPath = null;
    }

    partial void OnHasResultImageChanged(bool value)
    {
        DownloadPreviewCommand.NotifyCanExecuteChanged();
        RaiseEmptyStateAction();
    }

    private bool CanDownloadPreview()
        => HasResultImage && _downloadablePreview
            && (PreviewDestination(out bool inMemory) is not null || (inMemory && _shell.Dialogs is not null));

    private void DownloadPreview()
    {
        string? previewPath = _lastLivePreviewPath;
        if (!_downloadablePreview || previewPath is null || !File.Exists(previewPath))
        {
            return;
        }

        string? destination = PreviewDestination(out bool inMemory);
        if (destination is null && inMemory)
            destination = _shell.Dialogs?.PickSave(L.T("PNG 图案|*.png"), ".png", "live-preview.png");
        if (destination is null)
            return;
        try
        {
            File.Copy(previewPath, destination, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _shell.ShowToast(L.T("导出失败"), L.Error(exception), ToastKind.Error);
            _shell.AppendLog(JobDiagnostics.FormatLog(L.T("导出失败") + " · " + destination, exception));
            return;
        }

        _shell.SetLastOutputPath(destination);
        _shell.ShowToast(L.T("预览已导出"), destination, ToastKind.Success);
        _shell.AppendLog(L.F($"[{DateTime.Now:HH:mm:ss}] 预览已导出：{destination}\n"));
    }

    private string? PreviewDestination(out bool inMemory)
    {
        string path = SelectedFamily switch
        {
            OpticalDiscFamily.Dvd => (IsCalibrationPreview ? _state.DvdImagePath : _state.DvdIsoPath).Trim(),
            OpticalDiscFamily.BluRay => (IsCalibrationPreview ? _state.BdImagePath : _state.BdIsoPath).Trim(),
            _ => (IsCalibrationPreview ? _state.CdImagePath : _state.CdTrackPath).Trim(),
        };
        inMemory = IsCalibrationPreview && _shell.Design.PreviewSource(path).InMemory;
        if (!inMemory)
            return NextTo(path);

        // A composite's logical name has no directory. An unsaved design may
        // already have an output filename even before the disc image exists.
        return NextTo(_shell.ProjectFilePath) ?? NextTo(SelectedFamily switch
        {
            OpticalDiscFamily.Dvd => _state.DvdOutputPath.Trim(),
            OpticalDiscFamily.BluRay => _state.BdOutputPath.Trim(),
            _ => _state.CdOutputPath.Trim(),
        });

        static string? NextTo(string? source)
        {
            string? directory = Path.GetDirectoryName(source);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return null;
            string? name = Path.GetFileNameWithoutExtension(source);
            return Path.Combine(directory, (string.IsNullOrEmpty(name) ? "live-preview" : name) + "-preview.png");
        }
    }
}
