using DiscImageStudio.Localization;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.BluRay;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Core.Calibration;
using DiscImageStudio.Dvd;
using DiscImageStudio.Services;

namespace DiscImageStudio.ViewModels;

public partial class BurnViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly DiscParametersState _state;
    private readonly DesignViewModel _design;
    private readonly IOpticalDiscBurner _opticalDiscBurner;
    private CancellationTokenSource? _burnCancellation;
    private int _burnWriteSpeedRefreshRevision;
    private int _burnPreparationRevision;
    private string? _sourceIdentity;
    private bool _isPreparingBurn;
    // The speeds the current disc reported, kept so the status line can be re-worded after a
    // language switch without touching the drive again.
    private IReadOnlyList<OpticalWriteSpeed>? _supportedSpeeds;
    // Probe failures are cached for the same reason: their text carries an exception message
    // that must not be replaced by the idle hint after a language switch. The in-flight flags
    // keep a switch from showing the idle hint while a probe is still running.
    private string? _deviceStatusError;
    private string? _speedStatusError;
    private bool _isRefreshingDevices;
    private bool _isRefreshingSpeeds;
    // An empty or spinning-up drive is a state, not a speed failure: it blocks the burn and
    // replaces the fallback warning until a refresh reaches a disc.
    private OpticalMediaUnavailableReason? _mediaUnavailable;
    private int _mediaReadyRetries;
    // True while an automatic re-read is still coming for a drive that is getting ready: a
    // retry is waiting out its delay, or is waiting for the shell to go idle.
    private bool _mediaReadyRetryPending;
    private const int MaxMediaReadyRetries = 10;

    /// <summary>How long to wait before re-reading speeds from a drive that is still
    /// spinning up a disc. Tests shorten it.</summary>
    internal TimeSpan MediaReadyRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    [ObservableProperty]
    private IReadOnlyList<OpticalBurnDevice>? _devices;

    [ObservableProperty]
    private OpticalBurnDevice? _selectedDevice;

    [ObservableProperty]
    private string _deviceStatusText = L.T("进入此页面后会检测本机刻录机。");

    [ObservableProperty]
    private IReadOnlyList<BurnWriteSpeedOption> _speeds = [BurnWriteSpeedOption.Automatic];

    [ObservableProperty]
    private BurnWriteSpeedOption? _selectedSpeed = BurnWriteSpeedOption.Automatic;

    [ObservableProperty]
    private bool _isSpeedComboEnabled;

    [ObservableProperty]
    private bool _isSpeedRefreshEnabled;

    [ObservableProperty]
    private string _speedStatusText = L.T("放入可写盘片后读取其支持的速度；默认自动使用最低可用速度，以降低写入错误率。");

    public bool UseCalibrationPattern { get; }
    public Workspace PageWorkspace => UseCalibrationPattern ? Workspace.CalibrationBurn : Workspace.Burn;
    public string PageTitle => UseCalibrationPattern ? L.T("Standalone.BurnTitle") : L.T("刻录");

    [ObservableProperty]
    private string _sourceTitle = L.T("使用工程当前合成图与参数");

    [ObservableProperty]
    private string _sourceDetails = L.T("确保磁盘预留适量空间");

    [ObservableProperty]
    private bool _confirmChecked;

    // A DVD+RW keeps its format after an erase and never reports BLANK again, so the
    // user has to opt in explicitly before IMAPI is allowed to overwrite the disc.
    [ObservableProperty]
    private bool _allowRewritableOverwrite;

    [ObservableProperty]
    private bool _ejectOnSuccess;

    [ObservableProperty]
    private bool _isBurnRunning;

    public BurnViewModel(ShellViewModel shell, DiscParametersState state, DesignViewModel design)
        : this(shell, state, design, new WindowsImapiBurner())
    {
    }

    internal BurnViewModel(ShellViewModel shell, DiscParametersState state, DesignViewModel design,
        IOpticalDiscBurner opticalDiscBurner, bool useCalibrationPattern = false)
    {
        _shell = shell;
        _state = state;
        _design = design;
        _opticalDiscBurner = opticalDiscBurner;
        UseCalibrationPattern = useCalibrationPattern;
        RefreshDevicesCommand = new RelayCommand(() => _ = RefreshDevicesAsync(), () => !_shell.IsBusy);
        RefreshSpeedsCommand = new RelayCommand(() => _ = RefreshWriteSpeedsAsync(), () => !_shell.IsBusy);
        StartBurnCommand = new AsyncRelayCommand(() => StartStreamBurnAsync(), CanStartBurn);
        BurnPackageCommand = new AsyncRelayCommand(() => StartStreamBurnAsync(package: true),
            () => IsCdExtraBurn && CanStartBurn());
        ResumePictureCommand = new AsyncRelayCommand(() => StartStreamBurnAsync(resume: true),
            () => IsCdExtraBurn && !CdExtraTestWrite && IsSetupEnabled && SelectedDevice is not null);
        CancelBurnCommand = new RelayCommand(CancelStreamBurn, () => IsBurnRunning);
        _shell.BusyChanged += () =>
        {
            InvalidateConfirmation();
            OnPropertyChanged(nameof(IsSetupEnabled));
            OnPropertyChanged(nameof(CanEditDvdReadCompatibility));
            RefreshDevicesCommand.NotifyCanExecuteChanged();
            RefreshSpeedsCommand.NotifyCanExecuteChanged();
            UpdateActionState();
            CancelBurnCommand.NotifyCanExecuteChanged();
            // A becoming-ready retry that met a busy shell was held back; resume it now.
            if (!_shell.IsBusy && _mediaReadyRetryPending && !_isRefreshingSpeeds
                && _mediaUnavailable == OpticalMediaUnavailableReason.BecomingReady)
            {
                _ = RefreshWriteSpeedsAsync(isMediaReadyRetry: true);
            }
        };
        // The disc family is derived from the burn source (project family, or the calibration
        // target's family), so a project switch or a new target has to re-derive and re-arm.
        _shell.PropertyChanged += (_, args) =>
        {
            if (!UseCalibrationPattern && args.PropertyName is (nameof(ShellViewModel.IsProjectOpen)
                or nameof(ShellViewModel.CurrentProject)))
            {
                // A test write is a per-disc check; it never carries over to another project.
                // Confirming the project settings re-raises CurrentProject and keeps it.
                if (args.PropertyName is nameof(ShellViewModel.IsProjectOpen))
                    CdExtraTestWrite = false;
                OnFamilyInputsChanged();
            }
        };
        _state.PropertyChanged += (_, args) =>
        {
            if (!UseCalibrationPattern && args.PropertyName is
                nameof(DiscParametersState.DvdReadCompatibility) or nameof(DiscParametersState.DvdReadCompatibilityMode)
                or nameof(DiscParametersState.DvdUseRgbk))
            {
                OnPropertyChanged(nameof(DvdReadCompatibility));
                OnPropertyChanged(nameof(DvdReadCompatibilityMode));
                OnPropertyChanged(nameof(IsDvdRgbk));
                OnPropertyChanged(nameof(CanEditDvdReadCompatibility));
                UpdateSourceSummary();
            }
            if (args.PropertyName is nameof(DiscParametersState.CdMusicTracks) && !UseCalibrationPattern)
            {
                // Music edits change the material, not the medium: re-arm, no speed query.
                UpdateSourceSummary(refreshFiles: true);
            }
            else if (args.PropertyName is nameof(DiscParametersState.CdDataDirectory)
                    or nameof(DiscParametersState.CdExtraEnabled) or nameof(DiscParametersState.CdUseRgbk)
                && !UseCalibrationPattern
                && _shell.CurrentProject?.Family == OpticalDiscFamily.CompactDisc)
            {
                OnFamilyInputsChanged();
            }
            if (!UseCalibrationPattern && args.PropertyName == nameof(DiscParametersState.BdUseDiffraction))
            {
                OnPropertyChanged(nameof(UseBluRayDiffraction));
                UpdateSourceSummary();
            }
        };
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(IsSetupEnabled))
                NotifyColorModeEditability();
            if (args.PropertyName is nameof(IsBurnRunning))
            {
                CancelBurnCommand.NotifyCanExecuteChanged();
                _shell.RefreshCancelJobState();
            }
        };
    }

    public RelayCommand RefreshDevicesCommand { get; }

    public RelayCommand RefreshSpeedsCommand { get; }

    public IAsyncRelayCommand StartBurnCommand { get; }

    public IAsyncRelayCommand BurnPackageCommand { get; }
    public IAsyncRelayCommand ResumePictureCommand { get; }

    [ObservableProperty] private bool _cdExtraVerifyPicture;
    partial void OnCdExtraVerifyPictureChanged(bool value) => InvalidateConfirmation();

    public RelayCommand CancelBurnCommand { get; }

    public bool IsSetupEnabled => !_shell.IsBusy && !_isPreparingBurn;

    /// <summary>Exposed for the view's two-way bindings to the shared parameters, so the page
    /// can bind this view model directly like every other workspace page.</summary>
    public DiscParametersState State => _state;

    // Calibration burns replay the saved target, regardless of changes to the next-target setup.
    public bool DvdReadCompatibility
    {
        get => UseCalibrationPattern
            ? _shell.Calibration.Target?.Parameters.DvdReadCompatibility ?? false
            : !IsDvdRgbk && _state.DvdReadCompatibility;
        set
        {
            if (!UseCalibrationPattern && !IsDvdRgbk) _state.DvdReadCompatibility = value;
        }
    }

    public string DvdReadCompatibilityMode
    {
        get => UseCalibrationPattern
            ? _shell.Calibration.Target is { Parameters.DvdReadCompatibility: true } target
                ? target.EffectiveDvdReadCompatibilityMode : DvdReadCompatibilityModes.Current
            : _state.DvdReadCompatibilityMode;
        set
        {
            if (!UseCalibrationPattern && !IsDvdRgbk) _state.DvdReadCompatibilityMode = value;
        }
    }

    public bool CanEditDvdReadCompatibility => !UseCalibrationPattern && IsSetupEnabled && !IsDvdRgbk;

    public bool IsCdRgbk => !UseCalibrationPattern && _shell.CurrentProject?.IsCd == true && _state.CdUseRgbk;

    private bool IsCdRgbkAvailable => CdRgbkProject.IsAvailable(_shell.CurrentProject, _state);
    public bool ShowCdRgbkMode => !_state.CdExtraEnabled && !UseCalibrationPattern && _shell.CurrentProject?.IsCd == true;
    public bool CanEditCdRgbkMode => IsSetupEnabled && (IsCdRgbk || IsCdRgbkAvailable);
    public bool ShowCdRgbkHint => IsCdRgbk || !IsCdRgbkAvailable;

    public string CdRgbkHint => IsCdRgbkAvailable
        ? CdRgbkProject.ViewingHint : CdRgbkProject.UnavailableReason(_state);

    public bool IsDvdRgbk => IsDvdBurn && !UseCalibrationPattern && _state.DvdUseRgbk;

    private bool IsDvdRgbkAvailable => DvdRgbkProject.IsAvailable(_shell.CurrentProject, _state);
    public bool ShowDvdRgbkMode => !UseCalibrationPattern && IsDvdBurn;
    public bool CanEditDvdRgbkMode => IsSetupEnabled && (IsDvdRgbk || IsDvdRgbkAvailable);
    public bool ShowDvdRgbkHint => IsDvdRgbk || !IsDvdRgbkAvailable;

    public string DvdRgbkHint => DvdRgbkProject.WorkflowHint(_shell.CurrentProject, _state);

    /// <summary>Workspace navigation for the page's cross-workspace links.</summary>
    public IRelayCommand<Workspace> NavigateCommand => _shell.NavigateCommand;

    /// <summary>Disc family of the material about to be written: the calibration target's
    /// family while burning a target, otherwise the open project's family. Deriving it removes
    /// the old manual switch, which could be left on the wrong family and then failed at start
    /// with only a hint line to explain why.</summary>
    public bool IsDvdBurn => UseCalibrationPattern
        ? _shell.Calibration.Target?.Parameters.Kind == CalibrationDiscKind.Dvd
        : _shell.CurrentProject?.IsDvd ?? false;

    public bool IsBluRayBurn => UseCalibrationPattern
        ? _shell.Calibration.Target?.Parameters.Kind == CalibrationDiscKind.BluRay
        : _shell.CurrentProject?.IsBluRay ?? false;

    public bool ShowBluRayDiffraction => IsBluRayBurn && !UseCalibrationPattern;
    public bool UseBluRayDiffraction
    {
        get => ShowBluRayDiffraction && _state.BdUseDiffraction;
        set
        {
            if (ShowBluRayDiffraction) _state.BdUseDiffraction = value;
        }
    }

    /// <summary>Family chip in the page header; follows the material being written.</summary>
    public string FamilyLabel => UseCalibrationPattern
        ? _shell.Calibration.Target?.Parameters.Kind switch
        {
            CalibrationDiscKind.Dvd => "DVD",
            CalibrationDiscKind.BluRay => "BD",
            _ => "CD",
        }
        : _shell.CurrentProject?.FamilyLabel ?? "CD";

    /// <summary>A CD project in CD-Extra mode: music session plus picture session.</summary>
    public bool IsCdExtraBurn => !UseCalibrationPattern
        && _shell.CurrentProject?.Family == OpticalDiscFamily.CompactDisc
        && _state.CdExtraEnabled;

    /// <summary>CD-Extra only: the recorder simulates every WRITE (Test Write) and no session
    /// is closed, so a drive can be checked without using a disc.</summary>
    [ObservableProperty]
    private bool _cdExtraTestWrite;

    private IReadOnlyList<string>? _musicIdentityTracks;
    private string _musicIdentity = string.Empty;

    partial void OnCdExtraTestWriteChanged(bool value) => UpdateSourceSummary();

    private OpticalBurnMediaKind CurrentMediaKind => IsBluRayBurn
        ? OpticalBurnMediaKind.BluRayData
        : IsDvdBurn
            ? OpticalBurnMediaKind.DvdData
            : !UseCalibrationPattern && !IsCdExtraBurn && !string.IsNullOrWhiteSpace(_state.CdDataDirectory)
                ? OpticalBurnMediaKind.CdData : OpticalBurnMediaKind.CdAudio;

    /// <summary>Device→speeds→confirm gating: not busy, device chosen, checkbox ticked.</summary>
    private bool CanStartBurn()
        => !_shell.IsBusy
            && !_isPreparingBurn
            && SelectedDevice is not null
            && _mediaUnavailable is null
            && (!IsCdRgbk || IsCdRgbkAvailable)
            && (!IsDvdRgbk || IsDvdRgbkAvailable)
            && ConfirmChecked;

    /// <summary>Explains the disabled start button on itself: the tooltip names the missing
    /// precondition instead of leaving a dead button unexplained. Null while enabled.</summary>
    public string? StartBurnDisabledReason
    {
        get
        {
            if (_shell.IsBusy) return L.T("已有任务正在运行。");
            if (_isPreparingBurn) return L.T("正在准备刻录…");
            if (SelectedDevice is null) return L.T("请先选择刻录机。");
            if (_mediaUnavailable is not null)
                return _isRefreshingSpeeds ? L.T("正在读取当前盘片支持的刻录速度…") : GetMediaUnavailableText();
            if (IsCdRgbk && !IsCdRgbkAvailable)
                return CdRgbkProject.UnavailableReason(_state);
            if (IsDvdRgbk && !IsDvdRgbkAvailable)
                return L.T("DvdRgbk.ProjectRequired");
            if (!ConfirmChecked) return L.T("请先勾选刻录确认。");
            return null;
        }
    }

    private void InvalidateConfirmation()
    {
        _burnPreparationRevision++;
        ConfirmChecked = false;
        UpdateActionState();
    }

    partial void OnSelectedDeviceChanged(OpticalBurnDevice? value)
    {
        InvalidateConfirmation();
        _ = RefreshWriteSpeedsAsync();
    }

    partial void OnSelectedSpeedChanged(BurnWriteSpeedOption? value)
    {
        InvalidateConfirmation();
        UpdateActionState();
    }

    partial void OnConfirmCheckedChanged(bool value) => UpdateActionState();

    /// <summary>A source change (project switch, calibration target, calibration switch) moves
    /// the derived family, so confirmation, summary and speeds all have to re-derive.</summary>
    public void OnCalibrationTargetChanged() => OnFamilyInputsChanged();

    private void OnFamilyInputsChanged()
    {
        OnPropertyChanged(nameof(IsDvdBurn));
        OnPropertyChanged(nameof(IsCdRgbk));
        OnPropertyChanged(nameof(DvdReadCompatibility));
        OnPropertyChanged(nameof(DvdReadCompatibilityMode));
        OnPropertyChanged(nameof(IsDvdRgbk));
        OnPropertyChanged(nameof(CanEditDvdReadCompatibility));
        OnPropertyChanged(nameof(IsBluRayBurn));
        OnPropertyChanged(nameof(ShowBluRayDiffraction));
        OnPropertyChanged(nameof(UseBluRayDiffraction));
        OnPropertyChanged(nameof(IsCdExtraBurn));
        OnPropertyChanged(nameof(FamilyLabel));
        InvalidateConfirmation();
        UpdateSourceSummary();
        UpdateActionState();
        _ = RefreshWriteSpeedsAsync();
    }

    private void NotifyColorModeEditability()
    {
        OnPropertyChanged(nameof(CanEditCdRgbkMode));
        OnPropertyChanged(nameof(CanEditDvdRgbkMode));
    }

    public void UpdateSourceSummary() => UpdateSourceSummary(refreshFiles: false);

    /// <param name="refreshFiles">Re-read the music files' sizes and dates. Parameter edits
    /// reuse the last reading; a music-list change or opening the page refreshes it.</param>
    public void UpdateSourceSummary(bool refreshFiles)
    {
        if (!UseCalibrationPattern)
        {
            NotifyColorModeEditability();
            OnPropertyChanged(nameof(ShowCdRgbkMode));
            OnPropertyChanged(nameof(ShowCdRgbkHint));
            OnPropertyChanged(nameof(CdRgbkHint));
            OnPropertyChanged(nameof(ShowDvdRgbkMode));
            OnPropertyChanged(nameof(ShowDvdRgbkHint));
            OnPropertyChanged(nameof(DvdRgbkHint));
        }
        string identity;
        if (UseCalibrationPattern)
        {
            CalibrationTarget? target = _shell.Calibration.Target;
            if (target is null)
            {
                SourceTitle = L.T("尚未创建标定图案");
                SourceDetails = L.T("请先在标定工作区创建图案，再回到这里刻录。");
                identity = "calibration:none";
            }
            else
            {
                CalibrationParameters p = target.Parameters;
                SourceTitle = L.F($"标定图案 · {FamilyLabel} · {target.Id[..8]}");
                string encoding = p.Kind switch
                {
                    CalibrationDiscKind.BluRay => L.F($"位长 {p.LinearDensity:0.######} nm · ")
                        + (p.BluRayInvertMapping ? L.T("反转 3T/6T") : L.T("标准 3T/6T"))
                        + L.F($" · 绘图 LBA {p.DrawingStartSector}–{(p.DrawingEndSectorExclusive == 0 ? p.Sectors : p.DrawingEndSectorExclusive) - 1}"),
                    CalibrationDiscKind.Dvd => L.F($"位长 {p.LinearDensity:0.######} nm"),
                    _ => L.F($"线速度 {p.LinearDensity:0.######} mm/s · ")
                        + (_shell.Calibration.CdInterleave ? L.T("延迟交织") : L.T("未交织")),
                };
                SourceDetails = L.F($"绘图区 {p.InnerRadiusMm:0.######}–{p.OuterRadiusMm:0.######} mm")
                    + L.F($" · {p.Sectors} 扇区 · {encoding}\n")
                    + L.T("按标定图案记录的盘型与参数写入。");
                identity = $"calibration:{target.Id}:{p}:{target.EffectiveDvdReadCompatibilityMode}:{_shell.Calibration.CdInterleave}";
            }
        }
        else if (IsDvdBurn)
        {
            string dataSuffix = string.IsNullOrWhiteSpace(_state.DvdDataDirectory)
                ? string.Empty
                : _state.DvdFilesAtOuterRing ? L.T("；文件位于外圈，图案位于其内侧") : L.T("；文件位于内圈，图案位于其外侧");
            SourceTitle = _design.HasLayers
                ? L.T("使用工程当前合成图与参数")
                : L.T("请先在设计页导入图片");
            SourceDetails = _design.HasLayers
                ? L.T("确保磁盘预留适量空间") + dataSuffix
                : L.T("合成图会自动生成本页输入。") + dataSuffix;
            if (IsDvdRgbk) SourceDetails += " · " + L.T("ColorArtwork.Mode");
            identity = string.Join("\u001f", "dvd", _design.CompositeRevision, _state.DvdTotalSectors, _state.DvdUsableSectors,
                _state.DvdInnerRadius, _state.DvdOuterRadius,
                _state.DvdPitchLinear, _state.DvdPitchQuadratic, _state.DvdPitchCubic,
                _state.DvdDataDirectory, _state.DvdVolumeLabel, _state.DvdFilesAtOuterRing, _state.DvdOuterRingBleed, _state.DvdReadCompatibility,
                _state.DvdReadCompatibilityMode, IsDvdRgbk,
                _state.ToneDitherStrength, _state.ToneBrightness, _state.ToneSrgbLinearization);
        }
        else if (IsBluRayBurn)
        {
            string dataSuffix = string.IsNullOrWhiteSpace(_state.BdDataDirectory)
                ? string.Empty
                : _state.BdFilesAtOuterRing ? L.T("；文件位于外圈，图案位于其内侧") : L.T("；文件位于内圈，图案位于其外侧");
            SourceTitle = _design.HasLayers
                ? L.T("使用工程当前合成图与参数")
                : L.T("请先在设计页导入图片");
            string polarity = UseBluRayDiffraction ? L.T("ColorArtwork.Mode")
                : _state.BdInvertMapping ? L.T("反转 3T/6T") : L.T("标准 3T/6T");
            SourceDetails = _design.HasLayers
                ? L.F($"确保磁盘预留适量空间 · {polarity}") + dataSuffix
                : L.F($"合成图会自动生成本页输入。 · {polarity}") + dataSuffix;
            identity = string.Join("\u001f", "bd", _design.CompositeRevision, _state.BdTotalSectors, _state.BdUsableSectors,
                _state.BdInnerRadius, _state.BdOuterRadius, _state.BdDataDirectory,
                _state.BdPitchLinear, _state.BdPitchQuadratic, _state.BdPitchCubic,
                _state.BdVolumeLabel, _state.BdInvertMapping, _state.BdFilesAtOuterRing, _state.BdOuterRingBleed, UseBluRayDiffraction,
                _state.ToneDitherStrength, _state.ToneBrightness, _state.ToneSrgbLinearization);
        }
        else
        {
            SourceTitle = _design.HasLayers
                ? L.T("使用工程当前合成图与参数")
                : L.T("请先在设计页导入图片");
            // The encoding is part of the material actually written, and the burn page has
            // no switch of its own: surfacing it here keeps the streamed bytes explainable.
            string encoding = IsCdExtraBurn
                ? L.F($"CD-Extra · 第 1 区段 {_state.CdMusicTracks.Count} 首音乐 · 第 2 区段图片数据轨")
                    + (CdExtraTestWrite ? L.T(" · 模拟写入") : string.Empty)
                : IsCdRgbk ? L.T("ColorArtwork.Mode") : string.IsNullOrWhiteSpace(_state.CdDataDirectory)
                    ? _state.CdInterleave ? L.T("CD 音轨 · 启用延迟交织") : L.T("CD 音轨 · 未交织")
                    : L.F($"CD 数据盘 · 文件位于{(_state.CdFilesAtOuterRing ? L.T("外圈") : L.T("内圈"))}");
            SourceDetails = _design.HasLayers
                ? L.F($"确保磁盘预留适量空间 · {encoding}")
                : L.F($"合成图会自动生成本页输入。 · {encoding}");
            identity = string.Join("\u001f", "cd", _design.CompositeRevision, _state.CdSectors, _state.CdUsableSectors,
                _state.CdInnerRadius, _state.CdOuterRadius, _state.CdInterleave, IsCdRgbk,
                _state.CdPitchLinear, _state.CdPitchQuadratic, _state.CdPitchCubic,
                _state.CdDataDirectory, _state.CdVolumeLabel, _state.CdFilesAtOuterRing, _state.CdOuterRingBleed,
                _state.ToneDitherStrength, _state.ToneLevels, _state.ToneBrightness,
                _state.ToneSrgbLinearization, IsCdExtraBurn, CdExtraTestWrite, DescribeMusicIdentity(refreshFiles));
        }

        if (!string.Equals(identity, _sourceIdentity, StringComparison.Ordinal))
        {
            _sourceIdentity = identity;
            InvalidateConfirmation();
        }
    }

    /// <summary>Re-reads the cached source, device and speed text. The source identity is
    /// unchanged, so confirmation and detected devices stay exactly where they were.</summary>
    internal void Relocalize()
    {
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(FamilyLabel));
        UpdateSourceSummary();
        if (_isRefreshingDevices)
        {
            DeviceStatusText = L.T("正在检测刻录机…");
        }
        else if (Devices is { } devices)
        {
            DeviceStatusText = devices.Count == 0
                ? L.T("未检测到可用的光盘刻录机。请连接刻录机后点按「刷新」。")
                : L.F($"检测到 {devices.Count} 台刻录机");
        }
        else
        {
            DeviceStatusText = _deviceStatusError is { } deviceError
                ? L.T("检测刻录机失败：") + deviceError
                : L.T("进入此页面后会检测本机刻录机。");
        }

        foreach (BurnWriteSpeedOption option in Speeds)
        {
            option.RefreshLabel();
        }

        OnPropertyChanged(nameof(SelectedSpeed));
        if (SelectedDevice is null)
        {
            SpeedStatusText = L.T("请先选择刻录机。");
        }
        else if (_isRefreshingSpeeds)
        {
            SpeedStatusText = L.T("正在读取当前盘片支持的刻录速度…");
        }
        else if (_supportedSpeeds is { } supported)
        {
            OpticalBurnMediaKind mediaKind = CurrentMediaKind;
            SpeedStatusText = supported.Count == 0
                ? GetUnavailableSpeedText(mediaKind)
                : L.F($"当前盘片报告 {supported.Count} 种写入配置；自动模式将使用最低值 ")
                    + L.F($"{FormatBurnWriteSpeed(supported[0], mediaKind)}，最终以刻录机采用值为准。");
        }
        else if (_mediaUnavailable is not null)
        {
            SpeedStatusText = GetMediaUnavailableText();
        }
        else if (_speedStatusError is { } speedError)
        {
            SpeedStatusText =
                L.T("未能读取当前盘片速度，将使用刻录接口的保守回退设置：") + speedError;
        }

        UpdateActionState();
    }

    private void UpdateActionState()
    {
        StartBurnCommand.NotifyCanExecuteChanged();
        BurnPackageCommand.NotifyCanExecuteChanged();
        ResumePictureCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StartBurnDisabledReason));
    }

    internal async Task RefreshDevicesAsync()
    {
        if (_shell.IsBusy)
        {
            return;
        }

        Devices = null;
        _deviceStatusError = null;
        _isRefreshingDevices = true;
        DeviceStatusText = L.T("正在检测刻录机…");
        try
        {
            IReadOnlyList<OpticalBurnDevice> devices =
                await _opticalDiscBurner.GetDevicesAsync();
            Devices = devices;
            SelectedDevice = devices.Count == 0 ? null : devices[0];
            DeviceStatusText = devices.Count == 0
                ? L.T("未检测到可用的光盘刻录机。请连接刻录机后点按「刷新」。")
                : L.F($"检测到 {devices.Count} 台刻录机");
        }
        catch (Exception exception)
        {
            Devices = null;
            SelectedDevice = null;
            _deviceStatusError = exception.Message;
            DeviceStatusText = L.T("检测刻录机失败：") + exception.Message;
        }
        finally
        {
            _isRefreshingDevices = false;
            UpdateActionState();
        }
    }

    /// <summary>The drive card saw the disc in <paramref name="deviceId"/> appear, disappear or
    /// change. Re-read speeds when that is this page's drive and nothing owns the recorder.</summary>
    internal void OnDriveMediaChanged(string deviceId)
    {
        if (_shell.IsBusy || _isPreparingBurn || IsBurnRunning
            || !string.Equals(SelectedDevice?.Id, deviceId, StringComparison.Ordinal))
        {
            return;
        }

        // A different disc needs its own confirmation.
        InvalidateConfirmation();
        _ = RefreshWriteSpeedsAsync();
    }

    internal Task RefreshWriteSpeedsAsync() => RefreshWriteSpeedsAsync(isMediaReadyRetry: false);

    private async Task RefreshWriteSpeedsAsync(bool isMediaReadyRetry)
    {
        if (_shell.IsBusy)
        {
            return;
        }

        if (!isMediaReadyRetry)
        {
            _mediaReadyRetries = 0;
        }

        int revision = ++_burnWriteSpeedRefreshRevision;
        OpticalWriteSpeed? previousSpeed = SelectedSpeed?.Speed;
        Speeds = [BurnWriteSpeedOption.Automatic];
        SelectedSpeed = BurnWriteSpeedOption.Automatic;
        _supportedSpeeds = null;
        _speedStatusError = null;
        // The media gate stays closed while the probe runs, so Burn cannot slip through
        // between "no disc" and the new answer. Only the outcome below clears it.
        _mediaReadyRetryPending = false;

        if (SelectedDevice is not OpticalBurnDevice device)
        {
            // This call owns the latest revision, so it also clears the in-flight marker the
            // superseded probe will no longer clear.
            _isRefreshingSpeeds = false;
            _mediaUnavailable = null;
            UpdateActionState();
            IsSpeedComboEnabled = false;
            IsSpeedRefreshEnabled = false;
            SpeedStatusText = L.T("请先选择刻录机。");
            return;
        }

        OpticalBurnMediaKind mediaKind = CurrentMediaKind;
        _isRefreshingSpeeds = true;
        IsSpeedComboEnabled = false;
        IsSpeedRefreshEnabled = false;
        SpeedStatusText = L.T("正在读取当前盘片支持的刻录速度…");
        try
        {
            IReadOnlyList<OpticalWriteSpeed> speeds =
                await _opticalDiscBurner.GetSupportedWriteSpeedsAsync(
                    device.Id,
                    mediaKind);
            if (revision != _burnWriteSpeedRefreshRevision)
            {
                return;
            }

            _mediaUnavailable = null;
            List<BurnWriteSpeedOption> options = [BurnWriteSpeedOption.Automatic];
            options.AddRange(speeds.Select(speed => new BurnWriteSpeedOption(
                speed,
                FormatBurnWriteSpeed(speed, mediaKind))));
            Speeds = options;
            _supportedSpeeds = speeds;
            int selectedIndex = previousSpeed is null
                ? 0
                : options.FindIndex(option => option.Speed == previousSpeed);
            SelectedSpeed = selectedIndex < 0 ? options[0] : options[selectedIndex];
            SpeedStatusText = speeds.Count == 0
                ? GetUnavailableSpeedText(mediaKind)
                : L.F($"当前盘片报告 {speeds.Count} 种写入配置；自动模式将使用最低值 ")
                    + L.F($"{FormatBurnWriteSpeed(speeds[0], mediaKind)}，最终以刻录机采用值为准。");
        }
        catch (OpticalMediaUnavailableException unavailable)
        {
            if (revision == _burnWriteSpeedRefreshRevision)
            {
                _mediaUnavailable = unavailable.Reason;
                _mediaReadyRetryPending = unavailable.Reason == OpticalMediaUnavailableReason.BecomingReady
                    && _mediaReadyRetries < MaxMediaReadyRetries;
                if (_mediaReadyRetryPending)
                {
                    _mediaReadyRetries++;
                    _ = RetryWhenMediaReadyAsync(revision);
                }

                SpeedStatusText = GetMediaUnavailableText();
            }
        }
        catch (Exception exception)
        {
            if (revision == _burnWriteSpeedRefreshRevision)
            {
                _mediaUnavailable = null;
                _speedStatusError = exception.Message;
                SpeedStatusText =
                    L.T("未能读取当前盘片速度，将使用刻录接口的保守回退设置：") + exception.Message;
            }
        }
        finally
        {
            if (revision == _burnWriteSpeedRefreshRevision)
            {
                _isRefreshingSpeeds = false;
                // Without a disc there is nothing to choose; refresh stays available.
                IsSpeedComboEnabled = _mediaUnavailable is null;
                IsSpeedRefreshEnabled = true;
                UpdateActionState();
            }
        }
    }

    private async Task RetryWhenMediaReadyAsync(int revision)
    {
        await Task.Delay(MediaReadyRetryDelay);
        // Any newer refresh (device, family, manual, drive card) supersedes this retry.
        if (revision != _burnWriteSpeedRefreshRevision
            || _mediaUnavailable != OpticalMediaUnavailableReason.BecomingReady)
        {
            return;
        }

        // A busy shell would make the refresh return without a result; keep the retry
        // pending and let the idle transition in the BusyChanged handler run it.
        if (!_shell.IsBusy)
        {
            await RefreshWriteSpeedsAsync(isMediaReadyRetry: true);
        }
    }

    private string GetMediaUnavailableText()
        => _mediaUnavailable == OpticalMediaUnavailableReason.NoMedia
            ? L.T("Burn.InsertBlankDisc")
            : _mediaReadyRetryPending
                ? L.T("Burn.MediaBecomingReady")
                : L.T("Burn.MediaStillNotReady");

    private static string GetUnavailableSpeedText(OpticalBurnMediaKind mediaKind)
        => mediaKind == OpticalBurnMediaKind.DvdData
            ? L.T("当前盘片未提供可选速度，将自动选择。若需擦除盘片，擦除后会重新读取速度。")
            : L.T("当前盘片未报告可选速度，将使用刻录接口的保守回退设置。");

    private static string FormatBurnWriteSpeed(
        OpticalWriteSpeed speed,
        OpticalBurnMediaKind mediaKind)
    {
        string rotation = speed.RotationTypeIsPureCav ? " · CAV" : string.Empty;
        return $"{speed.GetMultiplier(mediaKind):0.#}×"
            + $" · {speed.GetMegabytesPerSecond(mediaKind):0.0} MB/s{rotation}";
    }

    private async Task StartStreamBurnAsync(bool resume = false, bool package = false)
    {
        if (_shell.IsBusy || _isPreparingBurn)
        {
            _shell.ShowToast(L.T("操作未执行"), L.T("已有任务正在运行。"), ToastKind.Info);
            return;
        }

        bool ownsBusyState = false;
        _isPreparingBurn = true;
        OnPropertyChanged(nameof(IsSetupEnabled));
        OnPropertyChanged(nameof(CanEditDvdReadCompatibility));
        UpdateActionState();
        try
        {
            if (SelectedDevice is not OpticalBurnDevice device)
            {
                throw new ArgumentException(L.T("请选择刻录机。"));
            }

            if (resume)
            {
                if (!IsCdExtraBurn || CdExtraTestWrite || _opticalDiscBurner is not ICdExtraBurner burner) return;
                string? path = _shell.Dialogs?.PickCdExtraCheckpoint();
                if (path is null || !await _shell.ConfirmAsync(L.T("图案断点续写与校验"),
                    device.DisplayName + "\n" + path + "\n\n" + L.T("确认原盘与已写数据后续写缺失部分。已封盘时只读校验。"),
                    L.T("继续")) || _shell.IsBusy || SelectedDevice != device || !IsCdExtraBurn || CdExtraTestWrite) return;
                ownsBusyState = true;
                _shell.SetBusy(true);
                IsBurnRunning = true;
                var recoveryCancellation = _burnCancellation = new CancellationTokenSource();
                _shell.BeginDockJob(L.T("图案断点续写与校验"), determinate: true);
                var recoveryProgress = new Progress<OpticalBurnProgress>(p =>
                {
                    if (_burnCancellation != recoveryCancellation) return;
                    _shell.ReportDockJob(p.Message, p.Fraction * 100);
                    if (p.Stage is "diagnostic" or "reconnect" or "finalize" or "complete") _shell.AppendLog(p.Message + "\n");
                });
                long sectors = await burner.ResumeCdExtraPictureAsync(device.Id, path, recoveryProgress, recoveryCancellation.Token);
                _shell.CompleteDockJob(L.T("图案读回校验通过") + $" · {sectors:N0}");
                _shell.ShowToast(L.T("图案读回校验通过"), device.DisplayName, ToastKind.Success);
                return;
            }

            if (!ConfirmChecked)
            {
                throw new ArgumentException(L.T("请先勾选刻录确认。"));
            }

            bool dvd = IsDvdBurn;
            bool bluRay = IsBluRayBurn;
            bool calibration = UseCalibrationPattern;
            CdDiscParameters? cdRgbkOptions = IsCdRgbk ? CdRgbkProject.ReadOptions(_shell.CurrentProject, _state) : null;
            bool dvdRgbk = IsDvdRgbk;
            DvdStreamingOptions? rgbkOptions = dvdRgbk ? DvdRgbkProject.ReadOptions(_shell.CurrentProject, _state) : null;
            string? dvdCompatibilitySummary = dvd && DvdReadCompatibility
                ? DvdReadCompatibilityText.Summary(true, DvdReadCompatibilityMode) : null;
            int preparationRevision = _burnPreparationRevision;
            long artworkRevision = _design.CompositeRevision;
            string? expectedArtwork = null;
            OpticalBurnMediaKind mediaKind = CurrentMediaKind;
            BurnWriteSpeedOption selectedWriteSpeed = SelectedSpeed ?? BurnWriteSpeedOption.Automatic;
            bool ejectOnSuccess = EjectOnSuccess;
            OpticalBurnRequest? request = null;
            CdExtraBurnRequest? cdExtraRequest = null;
            string contentDescription;
            OpticalMediaCapacity capacity = await _opticalDiscBurner.GetMediaCapacityAsync(device.Id, mediaKind);
            if (preparationRevision != _burnPreparationRevision || !ConfirmChecked)
                return;
            CdAtipInfo? cdRgbkAtip = null;
            string cdCapacityWarning = string.Empty;
            if (cdRgbkOptions is not null)
            {
                CdAtipInfo? calibrated = CdRgbkProject.CalibratedAtip(cdRgbkOptions);
                cdRgbkAtip = CdRgbkProject.ResolveBurnAtip(calibrated, capacity);
                long writable = StreamBurnCapacity.Resolve(cdRgbkOptions.OutputSectors, capacity.WritableSectors, mediaKind);
                if (calibrated is not null && capacity.TotalSectors != calibrated.LeadOutSectors)
                {
                    cdCapacityWarning = L.Format("CdRgbk.CapacityDifference", calibrated.LeadOutSectors, capacity.TotalSectors)
                        + (writable < cdRgbkOptions.OutputSectors ? " " + L.T("CdRgbk.OuterEdgeClipped") : string.Empty)
                        + Environment.NewLine;
                }
                if (writable < cdRgbkOptions.OutputSectors)
                {
                    cdRgbkOptions = cdRgbkOptions with
                    {
                        SourceImageOuterRadiusMm = CdRgbkStreamingGenerator.GetArtworkFitRadiusMm(cdRgbkOptions),
                        UsableSectors = writable,
                    };
                }
            }
            if (rgbkOptions is not null && !capacity.SupportsDvdLayout(rgbkOptions.TotalSectors, rgbkOptions.OutputSectors))
                throw new ArgumentException(L.T("DvdRgbk.MediaRequired"));
            BluRayRewritablePreparation? bluRayPreparation = capacity.BluRayRewritablePreparation;
            if (package)
            {
                if (!IsCdExtraBurn || _opticalDiscBurner is not ICdExtraBurner) return;
                string? path = _shell.Dialogs?.PickOpen(L.T("Extra.BurnPackage"),
                    L.T("Extra.Package") + "|" + CdExtraPackage.ManifestName);
                if (path is null || !string.Equals(Path.GetFileName(path), CdExtraPackage.ManifestName,
                    StringComparison.OrdinalIgnoreCase)) return;
                string directory = Path.GetDirectoryName(path)!;
                bool simulate = CdExtraTestWrite;
                bool verify = CdExtraVerifyPicture;
                var loaded = await Task.Run(() => CdExtraPackage.Load(directory));
                if (preparationRevision != _burnPreparationRevision || !ConfirmChecked || _shell.IsBusy) return;
                string summary = $"{path}\n{device.DisplayName} · {selectedWriteSpeed.DisplayName}\n"
                    + string.Join("\n", loaded.Tracks.Select((track, index) => $"{index + 1}. {track.Title}"));
                if (!await _shell.ConfirmAsync(L.T("Extra.BurnPackage"), summary + "\n\n"
                    + L.T(simulate ? "Xaml.CdExtraTestWrite" : "Extra.PackageWarning"), L.T("确认刻录"))
                    || _shell.IsBusy || preparationRevision != _burnPreparationRevision || !ConfirmChecked) return;
                ownsBusyState = true;
                _shell.SetBusy(true);
                var operation = new CancellationTokenSource();
                _burnCancellation = operation;
                IsBurnRunning = true;
                _shell.BeginDockJob(L.T("Extra.BurnPackage"), determinate: false);
                Progress<string> log = new(message => _shell.AppendLog(message + "\n"));
                var prepared = await StaWorker.RunAsync(() =>
                {
                    var current = CdExtraPackage.Load(directory);
                    if (!current.Tracks.SequenceEqual(loaded.Tracks) || current.ArtworkSha256 != loaded.ArtworkSha256
                        || current.Geometry != loaded.Geometry || current.Tone != loaded.Tone)
                        throw new InvalidDataException(L.T("刻录来源或选项已变化，请重新确认后开始。"));
                    return current.CreateBurnRequest(directory, device.Id, selectedWriteSpeed.Speed,
                        operation.Token, ((IProgress<string>)log).Report);
                });
                operation.Token.ThrowIfCancellationRequested();
                _shell.BeginBurnDockJob(OpticalBurnMediaKind.CdAudio, prepared.PredictedTotalBytes);
                var progressReport = new Progress<OpticalBurnProgress>(p =>
                {
                    if (_burnCancellation == operation) _shell.ReportBurnProgress(p, operation.IsCancellationRequested);
                });
                await ((ICdExtraBurner)_opticalDiscBurner).BurnCdExtraAsync(prepared with
                {
                    TestWrite = simulate, EjectOnSuccess = ejectOnSuccess, VerifyPicture = verify,
                }, progressReport, operation.Token);
                _shell.CompleteDockJob(L.T(simulate ? "模拟写入完成" : "完成：流式刻录 ") + " " + path);
                return;
            }
            if (calibration)
            {
                CalibrationTarget target = _shell.Calibration.Target
                    ?? throw new ArgumentException(L.T("请先在标定工作区创建图案。"));
                bool interleave = _shell.Calibration.CdInterleave;
                if (!_shell.Calibration.EnsureSessionSavedForBurn())
                {
                    return;
                }

                if (!ReferenceEquals(target, _shell.Calibration.Target)
                    || interleave != _shell.Calibration.CdInterleave)
                {
                    throw new InvalidOperationException(L.T("标定图案已变化，请重新保存记录并确认刻录。"));
                }

                request = CreateCalibrationBurnRequest(target, interleave, device.Id, selectedWriteSpeed.Speed,
                    capacity.WritableSectors, AllowRewritableOverwrite, bluRayPreparation);
                string family = target.Parameters.Kind switch
                {
                    CalibrationDiscKind.Dvd => "DVD",
                    CalibrationDiscKind.BluRay => bluRayPreparation is null ? "BD" : "BD-RE",
                    _ => "CD",
                };
                contentDescription = L.F($"{family} 标定图案 · {target.Id[..8]}")
                    + L.F($" · {request.ContentLength / (request.MediaKind == OpticalBurnMediaKind.CdAudio ? CdDiscParameters.BytesPerSector : 2048)} 扇区 · {request.ContentLength / (1024.0 * 1024.0):F1} MiB");
            }
            else
            {
                // Layout and capacity determine the confirmation text. Only the write
                // callbacks need the pixels, so defer the full render until confirmed.
                string compositePath = _design.GetExportCompositePath();
                expectedArtwork = compositePath;
                if (bluRay)
                {
                    BluRayDiscParameters disc = BluRayDiffractionProject.ReadParameters(_state);
                    double imageOuterRadiusMm = UseBluRayDiffraction
                        ? BluRayDiffractionProject.ReadImageOuterRadius(_state, disc)
                        : disc.OutputOuterRadiusMm;
                    disc = disc with { UsableSectors = checked((uint)StreamBurnCapacity.Resolve(disc.OutputSectors, capacity.WritableSectors, mediaKind)) };
                    string media = bluRayPreparation is null
                        ? L.F($"BD-R · {disc.OutputSectors} 扇区")
                        : L.Format("Burn.BdReSectors", disc.OutputSectors);
                    BluRayIsoPlan plan = BluRayDiffractionProject.PrepareDrawing(_state, disc);
                    bool invert = _state.BdInvertMapping;
                    request = UseBluRayDiffraction
                        ? CreateBluRayDiffractionBurnRequest(compositePath, plan, imageOuterRadiusMm,
                            device.Id, selectedWriteSpeed.Speed, bluRayPreparation)
                        : CreateBluRayBurnRequest(compositePath, plan, imageOuterRadiusMm,
                            _state.BluRayTone, invert, device.Id, selectedWriteSpeed.Speed, bluRayPreparation);
                    contentDescription = media + $" · {plan.ContentLength / (1024.0 * 1024.0):F1} MiB"
                        + L.F($" · 绘图 LBA {plan.DrawingStartSector}–{plan.DrawingEndSectorExclusive - 1}")
                        + (plan.HasFileSystem ? L.F($" · 文件：{(plan.FilesAtOuterRing ? L.T("外圈") : L.T("内圈"))}") : string.Empty)
                        + (UseBluRayDiffraction ? " · " + L.T("ColorArtwork.Mode")
                            : invert ? L.T(" · 反转 3T/6T") : L.T(" · 标准 3T/6T"));
                }
                else if (rgbkOptions is not null)
                {
                    DvdHybridStreamingPlan? plan = DvdRgbkProject.PrepareHybrid(rgbkOptions, _state);
                    bool recordable = DvdRgbkStreamingGenerator.GetMediaKind(rgbkOptions) == DvdRgbkMediaKind.DvdR;
                    void Produce(Stream output, CancellationToken token)
                    {
                        if (plan is null)
                            DvdRgbkStreamingGenerator.Generate(compositePath, output, rgbkOptions, cancellationToken: token);
                        else
                            DvdRgbkStreamingGenerator.GenerateHybrid(compositePath, output, rgbkOptions, plan, cancellationToken: token);
                    }
                    request = new OpticalBurnRequest(device.Id, OpticalBurnMediaKind.DvdData, rgbkOptions.ContentLength,
                        Produce, selectedWriteSpeed.Speed, OverwriteRewritableMedia: !recordable && AllowRewritableOverwrite)
                    {
                        RequiredDvdRwMediaId = recordable ? null : DvdRgbkStreamingGenerator.MediaId,
                        RequiredDvdRecordableTotalSectors = recordable ? rgbkOptions.TotalSectors : null,
                    };
                    contentDescription = L.T("ColorArtwork.Mode")
                        + L.F($" · {rgbkOptions.OutputSectors} 扇区 · {rgbkOptions.ContentLength / (1024.0 * 1024.0):F1} MiB");
                    if (plan is not null)
                        contentDescription += L.F($" · 绘图 LBA {plan.DrawingStartLba}–{plan.DrawingEndLbaExclusive - 1}");
                }
                else if (dvd)
                {
                    DvdStreamingOptions options = ReadDvdStreamingOptions();
                    options = options with
                    {
                        SourceImageOuterRadiusMm = options.OutputOuterRadiusMm,
                        UsableSectors = checked((uint)StreamBurnCapacity.Resolve(options.OutputSectors, capacity.WritableSectors, mediaKind)),
                    };
                    string dataDirectory = _state.DvdDataDirectory.Trim();
                    DvdHybridStreamingPlan? hybridPlan = dataDirectory.Length == 0
                        ? null
                        : DvdStreamingGenerator.PrepareHybrid(
                            dataDirectory,
                            options,
                            _state.ResolveVolumeLabel(OpticalDiscFamily.Dvd),
                            filesAtOuterRing: _state.DvdFilesAtOuterRing);
                    request = new OpticalBurnRequest(
                        device.Id,
                        OpticalBurnMediaKind.DvdData,
                        options.ContentLength,
                        (output, cancellationToken) =>
                        {
                            if (hybridPlan is null)
                            {
                                DvdStreamingGenerator.Generate(
                                    compositePath,
                                    output,
                                    options,
                                    cancellationToken: cancellationToken);
                            }
                            else
                            {
                                DvdStreamingGenerator.GenerateHybrid(
                                    compositePath,
                                    output,
                                    options,
                                    hybridPlan,
                                    cancellationToken: cancellationToken);
                            }
                        },
                        selectedWriteSpeed.Speed,
                        OverwriteRewritableMedia: AllowRewritableOverwrite);
                    contentDescription = hybridPlan is null
                        ? L.F($"DVD · {options.OutputSectors} 扇区 · {options.ContentLength / (1024.0 * 1024.0):F1} MiB")
                        : L.F($"DVD 混合盘 · {hybridPlan.FileCount} 个文件（{(_state.DvdFilesAtOuterRing ? L.T("外圈") : L.T("内圈"))}）")
                            + L.F($" · 绘图 LBA {hybridPlan.DrawingStartLba}–{hybridPlan.DrawingEndLbaExclusive - 1}")
                            + $" · {options.ContentLength / (1024.0 * 1024.0):F1} MiB";
                }
                else if (cdRgbkOptions is { } cdColor)
                {
                    request = new OpticalBurnRequest(device.Id, OpticalBurnMediaKind.CdAudio, cdColor.TotalBytes,
                        (output, token) => CdRgbkStreamingGenerator.Generate(compositePath, output, cdColor,
                            cancellationToken: token), selectedWriteSpeed.Speed)
                    {
                        RequiredCdAtip = cdRgbkAtip,
                    };
                    contentDescription = L.T("ColorArtwork.Mode")
                        + L.F($" · {cdColor.OutputSectors} 扇区 · {request.ContentLength / (1024.0 * 1024.0):F1} MiB");
                }
                else if (IsCdExtraBurn)
                {
                    if (_opticalDiscBurner is not ICdExtraBurner)
                        throw new NotSupportedException(L.T("当前的刻录后端不支持 CD-Extra 刻录；可以在导出页生成图片区段 ISO 后用其他软件刻录。"));
                    CdDiscParameters parameters = ReadCdGeneratedParameters();
                    parameters = parameters with
                    {
                        SourceImageOuterRadiusMm = parameters.SamplingImageOuterRadiusMm,
                        UsableSectors = StreamBurnCapacity.Resolve(parameters.OutputSectors, capacity.WritableSectors, mediaKind),
                    };
                    IReadOnlyList<string> music = _state.CdMusicTracks;
                    if (music.Count == 0)
                        throw new ArgumentException(L.T("CD-Extra 需要至少一首音乐：请在设计页添加音乐，或切换回“整盘图片”。"));
                    music = await CdMusicSources.ResolveAllAsync(music);
                    string dataDirectory = _state.CdDataDirectory.Trim();
                    string volumeLabel = _state.ResolveVolumeLabel(OpticalDiscFamily.CompactDisc);
                    bool filesAtOuterRing = _state.CdFilesAtOuterRing;
                    ToneProfile tone = _state.Tone;
                    bool testWrite = CdExtraTestWrite;
                    OpticalWriteSpeed? speed = selectedWriteSpeed.Speed;
                    (CdExtraBurnRequest Request, CdExtraPlan Plan) prepared = await StaWorker.RunAsync(() =>
                    {
                        CdExtraPlan extra = CdExtraPlanner.Plan(parameters, music,
                            dataDirectory.Length == 0 ? null : dataDirectory, volumeLabel, filesAtOuterRing);
                        return (CdExtraPlanner.CreateBurnRequest(compositePath, parameters, extra, dataDirectory, volumeLabel,
                            filesAtOuterRing, tone, device.Id, speed, testWrite), extra);
                    });
                    cdExtraRequest = prepared.Request with { VerifyPicture = CdExtraVerifyPicture };
                    CdExtraLayout layout = prepared.Plan.Layout!;
                    contentDescription = L.F($"CD-Extra · 第 1 区段 {music.Count} 首音乐（{CdMusicViewModel.FormatDuration(prepared.Plan.MusicDuration)}）")
                        + L.F($" · 第 2 区段图片预计从 LBA {layout.Session2StartLba:N0} 开始，约占盘面 {layout.PictureAreaFraction:P0}")
                        + (testWrite ? L.T(" · 模拟写入（不改变盘片）") : string.Empty);
                }
                else
                {
                    CdDiscParameters parameters = ReadCdGeneratedParameters();
                    parameters = parameters with
                    {
                        SourceImageOuterRadiusMm = parameters.SamplingImageOuterRadiusMm,
                        UsableSectors = StreamBurnCapacity.Resolve(parameters.OutputSectors, capacity.WritableSectors, mediaKind),
                    };
                    request = CreateCdBurnRequest(
                        compositePath,
                        parameters,
                        _state.CdDataDirectory,
                        _state.ResolveVolumeLabel(OpticalDiscFamily.CompactDisc),
                        _state.CdFilesAtOuterRing,
                        _state.CdInterleave,
                        _state.Tone,
                        device.Id,
                        selectedWriteSpeed.Speed);
                    contentDescription = request.MediaKind == OpticalBurnMediaKind.CdData
                        ? L.F($"CD 数据盘（DAO） · 文件位于{(_state.CdFilesAtOuterRing ? L.T("外圈") : L.T("内圈"))}")
                        : L.T("CD 音轨");
                    contentDescription += L.F($" · {parameters.OutputSectors} 扇区 · {request.ContentLength / (1024.0 * 1024.0):F1} MiB");
                }
            }

            if (dvdCompatibilitySummary is not null)
                contentDescription += Environment.NewLine + dvdCompatibilitySummary;

            if (request is not null) request = request with { EjectOnSuccess = ejectOnSuccess };
            if (cdExtraRequest is not null) cdExtraRequest = cdExtraRequest with { EjectOnSuccess = ejectOnSuccess };

            // In-app danger modal; default focus sits on the refusing button.
            string warning = cdExtraRequest is null
                ? (bluRayPreparation is not null
                    ? L.T("Burn.BdRePreflight")
                    : capacity.RequiresErase
                        ? L.T("擦除已有数据前会另行确认。开始后取消或断电可能使盘片报废。是否继续？")
                        : dvd && AllowRewritableOverwrite
                            ? L.T("已允许覆写 DVD±RW：非空白盘会被整盘擦除，空白盘照常写入。开始后取消或断电仍可能使盘片报废。是否继续？")
                            : L.T("仅允许空白盘。开始后取消或断电可能使盘片报废。是否继续？"))
                : cdExtraRequest.TestWrite
                    ? L.T("模拟写入：光驱按 Track-at-Once 走完全部写入命令，但不会改变盘片，也不会关闭区段。需要放入空白 CD-R。是否继续？")
                    : L.T("仅允许空白 CD-R 或已擦除的 CD-RW。先写入并关闭音乐区段，再按光驱报告的地址生成并写入图片区段，最后封盘。中途取消或断电可能使盘片报废；若音乐区段已关闭，音乐仍可在 CD 机播放。是否继续？");
            bool confirmed = await _shell.ConfirmAsync(
                L.T("确认开始流式刻录"),
                L.F($"即将写入：{device.DisplayName}\n{contentDescription}\n")
                    + cdCapacityWarning
                    + L.F($"请求速度：{selectedWriteSpeed.DisplayName}\n\n")
                    + warning,
                L.T("确认刻录"));
            if (!confirmed)
            {
                return;
            }

            if (_shell.IsBusy || preparationRevision != _burnPreparationRevision || !ConfirmChecked
                || (!calibration && artworkRevision != _design.CompositeRevision))
            {
                _shell.ShowToast(L.T("操作未执行"), L.T("刻录来源或选项已变化，请重新确认后开始。"), ToastKind.Info);
                return;
            }

            ownsBusyState = true;
            _shell.SetBusy(true);
            CancellationTokenSource burnCancellation = new();
            _burnCancellation = burnCancellation;
            IsBurnRunning = true;
            if (expectedArtwork is not null)
            {
                // SetBusy clears the checkbox and advances the revision on both burn pages.
                int confirmedRevision = _burnPreparationRevision;
                _shell.BeginDockJob(L.T("流式刻录"), determinate: false);
                _shell.JobStatusText = L.T("Burn.PreparingArtwork");
                await Dispatcher.Yield(DispatcherPriority.Background);
                burnCancellation.Token.ThrowIfCancellationRequested();
                string rendered = await _design.EnsureExportCompositeAsync();
                burnCancellation.Token.ThrowIfCancellationRequested();
                if (confirmedRevision != _burnPreparationRevision || artworkRevision != _design.CompositeRevision
                    || !string.Equals(expectedArtwork, rendered, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L.T("刻录来源或选项已变化，请重新确认后开始。"));
            }

            _isPreparingBurn = false;
            if (request is not null && bluRayPreparation is not null)
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                request = request with
                {
                    ConfirmBluRayRewritable = operation => dispatcher.InvokeAsync(
                            () => ConfirmBluRayRewritableAsync(device, operation))
                        .Task.Unwrap().GetAwaiter().GetResult(),
                };
            }
            else if (request is not null && capacity.RequiresErase)
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                bool ConfirmDataLoss(string media) => dispatcher.InvokeAsync(() => _shell.ConfirmAsync(
                    L.T("确认清除盘片数据"),
                    L.F($"光驱：{device.DisplayName}\n盘片：{media}\n\n")
                        + L.T("继续刻录将先擦除盘片，原有数据将丢失。是否继续？"),
                    L.T("擦除并刻录")))
                    .Task.Unwrap().GetAwaiter().GetResult();
                request = request.MediaKind is OpticalBurnMediaKind.CdAudio or OpticalBurnMediaKind.CdData
                    ? request with { ConfirmCdRwErase = () => ConfirmDataLoss("CD-RW") }
                    : request with { ConfirmDvdDataLoss = ConfirmDataLoss };
            }
            _shell.BeginBurnDockJob(cdExtraRequest is null ? request!.MediaKind : OpticalBurnMediaKind.CdAudio,
                cdExtraRequest?.PredictedTotalBytes ?? request!.ContentLength);
            _shell.AppendLog(
                L.F($"\n[{DateTime.Now:HH:mm:ss}] 开始流式刻录：{contentDescription}；")
                + L.F($"设备={device.DisplayName}；请求速度={selectedWriteSpeed.DisplayName}。\n"));
            Progress<OpticalBurnProgress> progress = new(value =>
            {
                if (!IsBurnRunning || !ReferenceEquals(_burnCancellation, burnCancellation))
                {
                    return;
                }

                _shell.ReportBurnProgress(value, cancellationRequested: burnCancellation.IsCancellationRequested);
            });
            OpticalBurnResult result;
            if (cdExtraRequest is not null)
            {
                CdExtraBurnResult extra = await ((ICdExtraBurner)_opticalDiscBurner).BurnCdExtraAsync(
                    cdExtraRequest, progress, burnCancellation.Token);
                result = new OpticalBurnResult(extra.DeviceId, OpticalBurnMediaKind.CdAudio,
                    extra.AudioBytesWritten + extra.DataBytesWritten, extra.Elapsed, extra.ActualWriteSpeed);
                _shell.AppendLog(L.F($"[{DateTime.Now:HH:mm:ss}] CD-Extra：音轨起点 LBA {string.Join(", ", extra.AudioTrackStarts)}；")
                    + L.F($"第 2 区段起点 LBA {extra.Session2StartLba}{(extra.TestWrite ? L.T("（模拟写入，未改变盘片）") : string.Empty)}。\n"));
            }
            else
            {
                result = await _opticalDiscBurner.BurnAsync(
                    request!,
                    progress,
                    burnCancellation.Token);
            }
            _shell.CompleteDockJob(L.T("完成：流式刻录 ") + contentDescription);
            _shell.AppendLog(
                L.F($"[{DateTime.Now:HH:mm:ss}] 流式刻录完成：{result.BytesWritten} 字节，")
                + L.F($"耗时 {result.Elapsed.TotalSeconds:F1} 秒")
                + (result.ActualWriteSpeed is null
                    ? "。\n"
                    : L.F($"，实际速度={FormatBurnWriteSpeed(result.ActualWriteSpeed, mediaKind)}。\n")));
            ConfirmChecked = false;
            if (cdExtraRequest?.TestWrite == true)
                _shell.ShowToast(L.T("模拟写入完成"), L.T("光驱接受了全部写入命令，盘片没有被改变。"), ToastKind.Success);
            else
                _shell.ShowToast(L.T("流式刻录完成"), L.T("流式刻录已经完成，可以取出光盘。"), ToastKind.Success);
        }
        catch (OperationCanceledException) when (_isPreparingBurn)
        {
            if (ownsBusyState) _shell.AbortDockJob(L.T("已取消"), expandLog: false);
        }
        catch (Exception exception) when (_isPreparingBurn)
        {
            string title = L.T("Burn.PreparationFailed");
            if (ownsBusyState) _shell.AbortDockJob(title, expandLog: true);
            _shell.AppendLog(JobDiagnostics.FormatLog(title, exception));
            _shell.ShowLogToast(title, exception.Message, ToastKind.Error);
        }
        catch (OperationCanceledException exception)
        {
            if (ownsBusyState) _shell.AbortDockJob(L.T("已取消：流式刻录"), expandLog: false);
            _shell.AppendLog(
                L.F($"[{DateTime.Now:HH:mm:ss}] 已取消流式刻录；当前盘片可能无法继续使用。\n"));
            _shell.AppendLog(OpticalBurnDiagnostics.FormatException(exception) + "\n");
        }
        catch (Exception exception)
        {
            if (ownsBusyState) _shell.AbortDockJob(L.T("失败：流式刻录"), expandLog: true);
            _shell.AppendLog(L.F($"[{DateTime.Now:HH:mm:ss}] 流式刻录失败：{exception.Message}\n"));
            _shell.AppendLog(OpticalBurnDiagnostics.FormatException(exception) + "\n");
            _shell.ShowLogToast(
                L.T("流式刻录未完成"),
                L.T("详情见窗口底部的任务日志。") + L.T("\n\n如果写入已经开始，当前盘片可能无法继续使用。"),
                ToastKind.Error);
        }
        finally
        {
            _burnCancellation?.Dispose();
            _burnCancellation = null;
            IsBurnRunning = false;
            InvalidateConfirmation();
            _isPreparingBurn = false;
            if (ownsBusyState)
            {
                _shell.SetBusy(false);
            }

            OnPropertyChanged(nameof(IsSetupEnabled));
            OnPropertyChanged(nameof(CanEditDvdReadCompatibility));
            UpdateActionState();
        }
    }

    /// <summary>Path, size and modification time of every music file: replacing a WAV after
    /// ticking the confirmation must re-arm it, because the burned samples would differ.
    /// The files are read again only for a new list or an explicit refresh; the burn itself
    /// re-checks every file before the first write.</summary>
    private string DescribeMusicIdentity(bool refreshFiles)
    {
        if (!_state.CdExtraEnabled) return string.Empty;
        IReadOnlyList<string> tracks = _state.CdMusicTracks;
        if (!refreshFiles && ReferenceEquals(tracks, _musicIdentityTracks)) return _musicIdentity;
        _musicIdentityTracks = tracks;
        return _musicIdentity = string.Join("|", tracks.Select(path =>
        {
            try
            {
                FileInfo file = new(path);
                return file.Exists ? $"{path}:{file.Length}:{file.LastWriteTimeUtc.Ticks}" : $"{path}:missing";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                return $"{path}:unreadable";
            }
        }));
    }

    private Task<bool> ConfirmBluRayRewritableAsync(OpticalBurnDevice device, BluRayRewritablePreparation operation)
    {
        (string title, string body, string action) = operation switch
        {
            BluRayRewritablePreparation.Format => ("Burn.BdReFormatTitle", "Burn.BdReFormatBody", "Burn.BdReFormatAction"),
            BluRayRewritablePreparation.Reformat => ("Burn.BdReReformatTitle", "Burn.BdReReformatBody", "Burn.BdReReformatAction"),
            BluRayRewritablePreparation.Overwrite => ("Burn.BdReOverwriteTitle", "Burn.BdReOverwriteBody", "Burn.BdReOverwriteAction"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        return _shell.ConfirmAsync(L.T(title), device.DisplayName + "\n\n" + L.T(body), L.T(action));
    }

    internal static OpticalBurnRequest CreateBluRayBurnRequest(
        string imagePath,
        BluRayIsoPlan plan,
        double imageOuterRadiusMm,
        ToneProfile tone,
        bool invert,
        string deviceId,
        OpticalWriteSpeed? writeSpeed,
        BluRayRewritablePreparation? preparation)
    {
        void Write(Stream output, BluRayIsoPlan writePlan, CancellationToken token)
        {
            BluRayGray8Raster raster = BluRayCompositeLoader.Load(imagePath, tone, token);
            BluRayImagePayloadMapping mapping = new(
                writePlan.Disc, raster, new BluRayRunLengthMapping(invert), imageOuterRadiusMm);
            BluRayIsoGenerator.GenerateToStream(output, writePlan, mapping, cancellationToken: token);
        }

        return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.BluRayData, plan.ContentLength,
            (output, token) => Write(output, plan, token), writeSpeed)
        {
            BluRayRewritablePreparation = preparation,
            ProduceMappedBluRayContent = preparation is null ? null
                : (output, firstSector, layoutSectors, token) =>
                    Write(output, plan.WithPhysicalLayout(firstSector, layoutSectors), token),
        };
    }

    internal static OpticalBurnRequest CreateBluRayDiffractionBurnRequest(
        string imagePath, BluRayIsoPlan plan, double imageOuterRadiusMm, string deviceId,
        OpticalWriteSpeed? writeSpeed, BluRayRewritablePreparation? preparation)
    {
        void Write(Stream output, BluRayIsoPlan writePlan, CancellationToken token)
        {
            BluRayDiffractionArtwork artwork = BluRayCompositeLoader.LoadDiffraction(imagePath, writePlan.Disc, imageOuterRadiusMm, token);
            BluRayIsoGenerator.GenerateDiffractionToStream(output, writePlan, artwork, cancellationToken: token);
        }

        return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.BluRayData, plan.ContentLength,
            (output, token) => Write(output, plan, token), writeSpeed)
        {
            BluRayRewritablePreparation = preparation,
            ProduceMappedBluRayContent = preparation is null ? null : (output, firstSector, layoutSectors, token) =>
                Write(output, plan.WithPhysicalLayout(firstSector, layoutSectors), token),
        };
    }

    // Build the layout before physical writing and capture all generation options.
    internal static OpticalBurnRequest CreateCdBurnRequest(
        string imagePath,
        CdDiscParameters parameters,
        string? dataDirectory,
        string volumeLabel,
        bool filesAtOuterRing,
        bool interleave,
        ToneProfile tone,
        string deviceId,
        OpticalWriteSpeed? writeSpeed)
    {
        parameters.Validate();
        ToneProfile capturedTone = tone.Normalized();
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.CdAudio, parameters.TotalBytes,
                (output, token) => CdTrackGenerator.GenerateToStream(imagePath, output, parameters,
                    interleave, cancellationToken: token, audioByteOrder: CdAudioByteOrder.LittleEndian,
                    tone: capturedTone), writeSpeed);
        }

        CdDataLayoutPlan plan = CdDataImageGenerator.PrepareLayout(dataDirectory.Trim(), parameters,
            string.IsNullOrWhiteSpace(volumeLabel) ? "CD_IMAGE" : volumeLabel.Trim(), filesAtOuterRing);
        return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.CdData, checked(parameters.OutputSectors * 2048),
            (output, token) => CdDataImageGenerator.GenerateToStream(imagePath, output, parameters, plan,
                cancellationToken: token, tone: capturedTone), writeSpeed);
    }

    // Request construction is separate from physical writing so the captured
    // calibration content can also be validated with an ordinary memory stream.
    internal static OpticalBurnRequest CreateCalibrationBurnRequest(
        CalibrationTarget target,
        bool cdInterleave,
        string deviceId,
        OpticalWriteSpeed? writeSpeed,
        long? writableSectors = null,
        bool overwriteRewritableMedia = false,
        BluRayRewritablePreparation? bluRayPreparation = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Parameters.Kind == CalibrationDiscKind.BluRay)
        {
            BluRayDiscParameters disc = CalibrationViewModel.BluRayParameters(target.Parameters);
            uint outputSectors = writableSectors.HasValue
                ? checked((uint)StreamBurnCapacity.Resolve(disc.OutputSectors, writableSectors.Value, OpticalBurnMediaKind.BluRayData))
                : disc.OutputSectors;
            BluRayPatternRangeMapping mapping = CalibrationViewModel.BluRayPatternMapping(target);
            void Write(Stream output, CancellationToken token) => BluRayStreamingGenerator.GenerateToStream(
                output, new BluRayStreamingOptions(disc, 0, outputSectors), mapping, cancellationToken: token);

            return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.BluRayData, checked((long)outputSectors * BluRayDiscParameters.BytesPerSector),
                Write, writeSpeed)
            {
                BluRayRewritablePreparation = bluRayPreparation,
                ProduceMappedBluRayContent = bluRayPreparation is null ? null
                    : (output, firstSector, layoutSectors, token) =>
                    {
                        // The frozen target samples positions against its captured address space.
                        if (firstSector != disc.FirstUserDataPhysicalSector || layoutSectors < outputSectors)
                            throw new InvalidOperationException(L.T("Burn.BdReCalibrationLayoutChanged"));
                        Write(output, token);
                    },
            };
        }

        if (target.Parameters.Kind == CalibrationDiscKind.Dvd)
        {
            DvdStreamingOptions options = CalibrationViewModel.DvdOptions(target);
            if (writableSectors.HasValue)
                options = options with { UsableSectors = checked((uint)StreamBurnCapacity.Resolve(options.OutputSectors, writableSectors.Value, OpticalBurnMediaKind.DvdData)) };
            options.Validate();
            return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.DvdData, options.ContentLength,
                (output, token) => DvdStreamingGenerator.GeneratePattern(target, output, options,
                    cancellationToken: token), writeSpeed,
                OverwriteRewritableMedia: overwriteRewritableMedia);
        }

        CdDiscParameters parameters = CdDiscParameters.FromCalibration(target);
        if (writableSectors.HasValue)
            parameters = parameters with { UsableSectors = StreamBurnCapacity.Resolve(parameters.OutputSectors, writableSectors.Value, OpticalBurnMediaKind.CdAudio) };
        parameters.Validate();
        return new OpticalBurnRequest(deviceId, OpticalBurnMediaKind.CdAudio, parameters.TotalBytes,
            (output, token) => CdTrackGenerator.GeneratePatternToStream(target, output, cdInterleave,
                cancellationToken: token, audioByteOrder: CdAudioByteOrder.LittleEndian,
                usableSectors: parameters.UsableSectors), writeSpeed);
    }

    private void CancelStreamBurn()
    {
        CancelBurnCommand.NotifyCanExecuteChanged();
        _shell.JobStatusText = _isPreparingBurn ? L.T("正在取消…") : L.T("正在请求停止刻录，请不要取出盘片…");
        _burnCancellation?.Cancel();
    }

    private CdDiscParameters ReadCdGeneratedParameters()
    {
        CdDiscParameters parameters = new(
            ParameterParser.ParsePositiveDouble(_state.CdInnerRadius, L.T("CD 内半径")),
            ParameterParser.ParsePositiveDouble(_state.CdOuterRadius, L.T("CD 外半径")),
            ParameterParser.ParsePositiveLong(_state.CdSectors, L.T("CD 扇区数")),
            PitchLinear: ParameterParser.ParseDouble(_state.CdPitchLinear, L.T("相对一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(_state.CdPitchQuadratic, L.T("相对二次项")),
            PitchCubic: ParameterParser.ParseDouble(_state.CdPitchCubic, L.T("相对三次项")),
            UsableSectors: _state.GetUsableSectors(OpticalDiscFamily.CompactDisc));
        parameters.Validate();
        return parameters;
    }

    private DvdStreamingOptions ReadDvdStreamingOptions()
    {
        int totalSectors = ParameterParser.ParsePositiveInt(_state.DvdTotalSectors, L.T("DVD 总扇区数"));
        DvdStreamingOptions options = new(
            checked((uint)totalSectors),
            ParameterParser.ParsePositiveDouble(_state.DvdInnerRadius, L.T("DVD 内半径")),
            ParameterParser.ParsePositiveDouble(_state.DvdOuterRadius, L.T("DVD 外半径")),
            PitchLinear: ParameterParser.ParseDouble(_state.DvdPitchLinear, L.T("DVD 轨距一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(_state.DvdPitchQuadratic, L.T("DVD 轨距二次项")),
            PitchCubic: ParameterParser.ParseDouble(_state.DvdPitchCubic, L.T("DVD 轨距三次项")),
            UsableSectors: checked((uint)_state.GetUsableSectors(OpticalDiscFamily.Dvd)),
            Tone: _state.DvdTone,
            ReadCompatibility: _state.DvdReadCompatibility,
            ReadCompatibilityMode: _state.DvdReadCompatibilityMode);
        options.Validate();
        return options;
    }

    /// <summary>One selectable write speed. The automatic entry names itself in the current
    /// language, so the label is computed and can notify without replacing the list (which
    /// would disturb the selection and the burn confirmation).</summary>
    // Selector indexes items by their hash. Notification subscriptions must not change an
    // option's identity when DisplayMemberPath creates or removes its label binding.
    public sealed class BurnWriteSpeedOption(
        OpticalWriteSpeed? Speed,
        string? SpeedLabel) : INotifyPropertyChanged
    {
        public OpticalWriteSpeed? Speed { get; } = Speed;
        public string? SpeedLabel { get; } = SpeedLabel;

        public static BurnWriteSpeedOption Automatic { get; } = new(null, null);

        public string DisplayName => Speed is null
            ? L.T("自动（最低速率，推荐）")
            : SpeedLabel ?? string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void RefreshLabel()
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }
}
