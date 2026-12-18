using DiscImageStudio.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.Core;
using DiscImageStudio.Cd;
using DiscImageStudio.Dvd;
using DiscImageStudio.BluRay;
using DiscImageStudio.Iso;
using DiscImageStudio.Services;
using System.IO;
using System.Text.Json;

namespace DiscImageStudio.ViewModels;

/// <summary>Export workspace: turns the design page's composite into the disc artifact file.
/// The disc family comes from the open project, so the CD and DVD parameter pages collapse
/// into this one; the generation geometry lives in the project settings. Streaming that same
/// material to a blank disc is the burn workspace's job. The tone parameters live with the
/// design page, next to the composite they affect; this workspace only passes the shared
/// values to the engine.</summary>
public partial class ExportViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly DiscParametersState _state;
    private readonly DesignViewModel _design;

    /// <summary>Exposed for the view's two-way bindings to the shared parameters.</summary>
    public DiscParametersState State => _state;

    public ExportViewModel(ShellViewModel shell, DiscParametersState state, DesignViewModel design)
    {
        _shell = shell;
        _state = state;
        _design = design;
        BrowseOutputCommand = new RelayCommand(BrowseOutput, () => !_shell.IsBusy);
        BrowseDataCommand = new RelayCommand(BrowseData, () => !_shell.IsBusy);
        SavePackageCommand = new AsyncRelayCommand(SavePackageAsync, () =>
            !_shell.IsBusy && IsCd && _state.CdExtraEnabled);
        GenerateCommand = new AsyncRelayCommand(GenerateAsync, () => !_shell.IsBusy
            && (!IsCdRgbk || IsCdRgbkAvailable)
            && (!IsDvdRgbk || IsDvdRgbkAvailable));
        _shell.BusyChanged += NotifyCommands;
        _shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ShellViewModel.IsProjectOpen)
                or nameof(ShellViewModel.CurrentProject))
            {
                OnPropertyChanged(nameof(IsCd));
                OnPropertyChanged(nameof(IsDvd));
                OnPropertyChanged(nameof(IsBluRay));
                OnPropertyChanged(nameof(FamilyLabel));
                RefreshOutputMode();
                UpdateSourceSummary();
            }
        };
        _design.DesignEdited += UpdateSourceSummary;
        _design.CanvasChanged += UpdateSourceSummary;
        _design.CdExtraPlanChanged += () => OnPropertyChanged(nameof(CdExtraSession2Hint));
        _design.CanvasChanged += RefreshOutputMode;
        _state.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(DiscParametersState.GenerationCanvasSize))
                UpdateSourceSummary();
            if (args.PropertyName is nameof(DiscParametersState.DvdUseRgbk) or nameof(DiscParametersState.DvdDataDirectory)
                or nameof(DiscParametersState.CdUseRgbk) or nameof(DiscParametersState.CdDataDirectory)
                or nameof(DiscParametersState.BdUseDiffraction) or nameof(DiscParametersState.CdExtraEnabled)
                or nameof(DiscParametersState.CdOutputPath) or nameof(DiscParametersState.CdSectors)
                or nameof(DiscParametersState.CdUsableSectors) or nameof(DiscParametersState.CdInnerRadius)
                or nameof(DiscParametersState.CdOuterRadius) or nameof(DiscParametersState.CdPitchLinear)
                or nameof(DiscParametersState.CdPitchQuadratic) or nameof(DiscParametersState.CdPitchCubic)
                or nameof(DiscParametersState.DvdTotalSectors) or nameof(DiscParametersState.DvdUsableSectors)
                or nameof(DiscParametersState.DvdInnerRadius) or nameof(DiscParametersState.DvdOuterRadius)
                or nameof(DiscParametersState.DvdPitchLinear) or nameof(DiscParametersState.DvdPitchQuadratic)
                or nameof(DiscParametersState.DvdPitchCubic))
                RefreshOutputMode();
            // A measured start belongs to one burned music session; other music invalidates it.
            if (args.PropertyName is nameof(DiscParametersState.CdMusicTracks))
                CdExtraSession2StartLba = string.Empty;
        };
        // Only a real project switch (close/open/new) clears it: confirming the project settings
        // re-raises CurrentProject for the same disc and must keep the typed value.
        _shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ShellViewModel.IsProjectOpen))
                CdExtraSession2StartLba = string.Empty;
        };
    }

    /// <summary>CD-Extra export only: where session 2 really starts on a disc whose music
    /// session was written by other software (the second number of cdrecord -msinfo). Empty
    /// uses the Track-at-Once prediction. Not saved: it describes one physical disc.</summary>
    [ObservableProperty]
    private string _cdExtraSession2StartLba = string.Empty;

    public string CdExtraSession2Hint => _design.CdExtraPlan?.Layout is { } layout
        ? L.F($"留空则按预计起点 LBA {layout.Session2StartLba:N0} 生成（假设第 1 区段按 Track-at-Once 刻录）。用其他软件刻录时，先刻录音乐区段并保持可追加，再填入 cdrecord -msinfo 输出的第二个数后重新生成。")
        : L.T("留空则按预计起点生成（假设第 1 区段按 Track-at-Once 刻录）。用其他软件刻录时，先刻录音乐区段并保持可追加，再填入 cdrecord -msinfo 输出的第二个数后重新生成。");

    public bool IsCd => _shell.CurrentProject?.IsCd ?? true;

    public bool IsDvd => _shell.CurrentProject?.IsDvd ?? false;

    public bool IsBluRay => _shell.CurrentProject?.IsBluRay ?? false;
    public bool IsBluRayDiffraction => IsBluRay && _state.BdUseDiffraction;
    public bool CanEditBluRayDiffraction => !_shell.IsBusy;
    public bool IsCdRgbk => IsCd && _state.CdUseRgbk;
    private bool IsCdRgbkAvailable => CdRgbkProject.IsAvailable(_shell.CurrentProject, _state);
    public bool ShowCdRgbkMode => !_state.CdExtraEnabled && _shell.CurrentProject?.IsCd == true;
    public bool CanEditCdRgbkMode => !_shell.IsBusy && (IsCdRgbk || IsCdRgbkAvailable);
    public bool ShowCdRgbkHint => IsCdRgbk || !IsCdRgbkAvailable;
    public bool ShowCdVolumeLabel => _state.UsesCdVolumeLabel && !IsCdRgbk;
    public bool ShowCdAudioEncoding => _state.IsCdAudioMode && !IsCdRgbk;
    public bool ShowCdCue => IsCdRgbk || _state.IsCdWaveOutput;
    public string CdOutputLabel => IsCdRgbk ? L.T("CdRgbk.WaveLabel") : _state.CdOutputLabel;
    public string CdOutputHint => IsCdRgbk ? string.Empty : _state.CdOutputHint;
    public string CdRgbkHint => IsCdRgbkAvailable
        ? CdRgbkProject.ViewingHint : CdRgbkProject.UnavailableReason(_state);
    public bool IsDvdRgbk => IsDvd && _state.DvdUseRgbk;
    private bool IsDvdRgbkAvailable => DvdRgbkProject.IsAvailable(_shell.CurrentProject, _state);
    public bool CanEditDvdRgbkMode => !_shell.IsBusy && (IsDvdRgbk || IsDvdRgbkAvailable);
    public bool ShowDvdRgbkHint => IsDvdRgbk || !IsDvdRgbkAvailable;
    public string DvdOutputLabel => L.T(IsDvdRgbk && !_state.HasDvdFiles ? "DvdRgbk.RawOutput" : "Xaml.OutputISO");
    public string DvdRgbkHint => DvdRgbkProject.WorkflowHint(_shell.CurrentProject, _state);

    /// <summary>False while the design page has no layers; the source row then offers the
    /// jump to where the picture comes from instead of a dead end.</summary>
    public bool HasLayers => _design.Layers.Count > 0;

    /// <summary>Family chip in the page header.</summary>
    public string FamilyLabel => _shell.CurrentProject?.FamilyLabel ?? "CD";

    /// <summary>Primary action label: the artifact differs per family (WAV track vs ISO).</summary>
    public string GenerateButtonText => IsBluRayDiffraction ? L.T("ColorArtwork.ExportAction")
        : IsDvdRgbk ? L.T("DvdRgbk.ExportAction")
        : IsCdRgbk ? L.T("CdRgbk.ExportAction")
        : !IsCd || _state.HasCdFiles || _state.CdExtraEnabled ? L.T("生成镜像") : L.T("生成音轨");

    /// <summary>The source card's jump into the project dialog, where the generation geometry
    /// is edited; every other workspace shows the same affordance for the same reason.</summary>
    public IAsyncRelayCommand OpenProjectSettingsCommand => _shell.EditProjectCommand;

    /// <summary>Workspace navigation for the page header's "下一步" action.</summary>
    public IRelayCommand<Workspace> NavigateCommand => _shell.NavigateCommand;

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand BrowseDataCommand { get; }

    public IAsyncRelayCommand GenerateCommand { get; }

    [ObservableProperty]
    private string _sourceSummary = L.T("请先在设计页导入图片。");

    /// <summary>The action label and source row are the page's cached text; both are composed
    /// from the current state so they re-read cleanly.</summary>
    internal void Relocalize()
    {
        RefreshOutputMode();
        OnPropertyChanged(nameof(CdExtraSession2Hint));
        UpdateSourceSummary();
    }

    private void RefreshOutputMode()
    {
        OnPropertyChanged(nameof(IsBluRayDiffraction));
        OnPropertyChanged(nameof(IsCdRgbk));
        OnPropertyChanged(nameof(ShowCdRgbkMode));
        OnPropertyChanged(nameof(CanEditCdRgbkMode));
        OnPropertyChanged(nameof(ShowCdRgbkHint));
        OnPropertyChanged(nameof(ShowCdVolumeLabel));
        OnPropertyChanged(nameof(ShowCdAudioEncoding));
        OnPropertyChanged(nameof(ShowCdCue));
        OnPropertyChanged(nameof(CdOutputLabel));
        OnPropertyChanged(nameof(CdOutputHint));
        OnPropertyChanged(nameof(CdRgbkHint));
        OnPropertyChanged(nameof(IsDvdRgbk));
        OnPropertyChanged(nameof(CanEditDvdRgbkMode));
        OnPropertyChanged(nameof(CanEditBluRayDiffraction));
        OnPropertyChanged(nameof(ShowDvdRgbkHint));
        OnPropertyChanged(nameof(DvdOutputLabel));
        OnPropertyChanged(nameof(DvdRgbkHint));
        OnPropertyChanged(nameof(GenerateButtonText));
        GenerateCommand.NotifyCanExecuteChanged();
        SavePackageCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommands()
    {
        BrowseOutputCommand.NotifyCanExecuteChanged();
        BrowseDataCommand.NotifyCanExecuteChanged();
        GenerateCommand.NotifyCanExecuteChanged();
        SavePackageCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditCdRgbkMode));
        OnPropertyChanged(nameof(CanEditDvdRgbkMode));
    }

    private void BrowseOutput()
    {
        if (IsBluRay)
        {
            string? iso = _shell.Dialogs?.PickSave(L.T("ISO 镜像|*.iso|所有文件|*.*"), ".iso", "bd-image.iso");
            if (iso is not null)
            {
                _state.BdOutputPath = iso;
            }
        }
        else if (IsDvd)
        {
            string? path = IsDvdRgbk
                ? PickDvdRgbkOutput()
                : _shell.Dialogs?.PickSave(L.T("ISO 镜像|*.iso|所有文件|*.*"), ".iso", "dvd-image.iso");
            if (path is not null)
            {
                _state.DvdOutputPath = path;
            }
        }
        else if (IsCdRgbk)
        {
            if (PickCdRgbkOutput() is string wav)
                _state.CdOutputPath = wav;
        }
        else if (_state.HasCdFiles || _state.CdExtraEnabled)
        {
            string? iso = _shell.Dialogs?.PickSave(L.T("ISO 镜像|*.iso|所有文件|*.*"), ".iso",
                _state.CdExtraEnabled ? "cd-extra-session2.iso" : "cd-image.iso");
            if (iso is not null)
            {
                _state.CdOutputPath = iso;
            }
        }
        else
        {
            string? wav = _shell.Dialogs?.PickSave(L.T("WAV 音轨（推荐）|*.wav|RAW 音轨（旧格式）|*.raw|所有文件|*.*"), ".wav", "cd-track.wav");
            if (wav is not null)
            {
                _state.CdOutputPath = wav;
            }
        }
    }

    private string? PickDvdRgbkOutput()
        => _shell.Dialogs?.PickSave(L.T("DvdRgbk.RawFilter"), ".iso", "dvd-rgbk.iso");

    private string? PickCdRgbkOutput()
        => _shell.Dialogs?.PickSave(L.T("CdRgbk.WaveFilter"), ".wav", "cd-rgbk.wav");

    private static bool IsCdRgbkOutputPath(string path)
        => string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase);

    private static bool IsDvdRgbkOutputPath(string path)
        => string.Equals(Path.GetExtension(path), ".iso", StringComparison.OrdinalIgnoreCase);

    private void BrowseData()
    {
        if (IsCd)
        {
            string? picked = _shell.Dialogs?.PickFolder(L.T("选择要放入 CD 数据盘的文件夹"));
            if (picked is not null)
            {
                _state.CdDataDirectory = picked;
            }

            return;
        }

        if (IsBluRay)
        {
            string? picked = _shell.Dialogs?.PickFolder(L.T("选择要放入蓝光盘的文件夹"));
            if (picked is not null)
            {
                _state.BdDataDirectory = picked;
            }

            return;
        }

        string? dvdFolder = _shell.Dialogs?.PickFolder(L.T("选择要放入 DVD 的文件夹"));
        if (dvdFolder is not null)
        {
            _state.DvdDataDirectory = dvdFolder;
        }
    }

    private void UpdateSourceSummary()
    {
        if (!_shell.IsProjectOpen)
        {
            SourceSummary = L.T("请先打开或新建一个工程。");
            return;
        }

        int layerCount = _design.Layers.Count;
        SourceSummary = layerCount == 0
            ? L.T("请先在设计页导入图片。")
            : L.F($"设计页合成图源（{_state.GenerationCanvasSize} px）");
        OnPropertyChanged(nameof(HasLayers));
    }

    public IAsyncRelayCommand SavePackageCommand { get; }

    private CdDiscParameters ReadCdGeometry()
    {
        CdDiscParameters parameters = new(
            ParameterParser.ParsePositiveDouble(_state.CdInnerRadius, L.T("内半径")),
            ParameterParser.ParsePositiveDouble(_state.CdOuterRadius, L.T("外半径")),
            ParameterParser.ParsePositiveLong(_state.CdSectors, L.T("总扇区数")),
            PitchLinear: ParameterParser.ParseDouble(_state.CdPitchLinear, L.T("相对一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(_state.CdPitchQuadratic, L.T("相对二次项")),
            PitchCubic: ParameterParser.ParseDouble(_state.CdPitchCubic, L.T("相对三次项")),
            UsableSectors: _state.GetUsableSectors(OpticalDiscFamily.CompactDisc));
        parameters.Validate();
        return parameters;
    }

    private async Task SavePackageAsync()
    {
        try
        {
            if (!_state.HasCdMusic || _state.HasCdFiles)
                throw new ArgumentException(L.T("Extra.PackageScope"));
            string? parent = _shell.Dialogs?.PickFolder(L.T("Extra.SavePackage"));
            if (parent is null) return;
            string directory = Path.Combine(parent, $"CD-Extra-{DateTime.Now:yyyyMMdd-HHmmss}");
            string manifest = Path.Combine(directory, CdExtraPackage.ManifestName);
            var geometry = ReadCdGeometry();
            var tracks = _state.CdMusicTracks.ToArray();
            var tone = _state.Tone;
            long revision = _design.CompositeRevision;
            string image = await _design.EnsureExportCompositeAsync();
            if (revision != _design.CompositeRevision || !_state.CdExtraEnabled || _state.HasCdFiles
                || !_state.CdMusicTracks.SequenceEqual(tracks) || geometry != ReadCdGeometry() || tone != _state.Tone)
                throw new ArgumentException(L.T("刻录来源或选项已变化，请重新确认后开始。"));
            await _shell.RunImageJobAsync(L.T("Extra.SavePackage"), manifest, (progress, token) =>
            {
                CdExtraPackage.Create(directory, image, tracks, geometry, tone,
                    message => progress.Report(new("cd", "prepare", message)), token);
                return new DiscImageResult(manifest);
            });
        }
        catch (Exception exception)
        {
            _shell.ShowToast(L.T("任务未完成"), L.Error(exception), ToastKind.Error);
        }
    }

    private async Task GenerateAsync()
    {
        try
        {
            // The composite renders here at export quality even when the design page has not
            // been visited in this session, so a reopened project can generate immediately.
            string compositePath = await _design.EnsureExportCompositeAsync();
            if (IsBluRay)
            {
                await GenerateBluRayAsync(compositePath);
            }
            else if (IsDvd)
            {
                await GenerateDvdAsync(compositePath);
            }
            else
            {
                await GenerateCdAsync(compositePath);
            }
        }
        catch (Exception exception)
        {
            _shell.AppendLog(JobDiagnostics.FormatLog(L.T("任务未完成"), exception));
            if (exception is ArgumentException or FormatException or OverflowException)
                _shell.ShowValidationError(exception);
            else
                _shell.ShowLogToast(L.T("任务未完成"), L.T("详情见窗口底部的任务日志。"), ToastKind.Error);
        }
    }

    private async Task GenerateCdAsync(string compositePath)
    {
        if (IsCdRgbk)
        {
            CdDiscParameters rgbkOptions = CdRgbkProject.ReadOptions(_shell.CurrentProject, _state);
            string wav = _state.CdOutputPath.Trim();
            if (!IsCdRgbkOutputPath(wav))
            {
                if (PickCdRgbkOutput() is not string picked) return;
                if (!IsCdRgbkOutputPath(picked)) throw new ArgumentException(L.T("CdRgbk.WaveRequired"));
                _state.CdOutputPath = wav = picked;
            }

            bool writeCue = _state.CdWriteCue;
            if (await _shell.RunImageJobAsync(L.T("CdRgbk.Generating"), wav,
                    (progress, token) => ExportCdRgbk(compositePath, wav, rgbkOptions, writeCue, progress, token)))
                _state.CdTrackPath = wav;
            return;
        }

        if (_state.CdExtraEnabled)
        {
            var tracks = _state.CdMusicTracks;
            long revision = _design.CompositeRevision;
            await CdMusicSources.ResolveAllAsync(tracks);
            if (!IsCd || !_state.CdExtraEnabled || !ReferenceEquals(tracks, _state.CdMusicTracks)
                || revision != _design.CompositeRevision || _shell.IsBusy)
                throw new ArgumentException(L.T("刻录来源或选项已变化，请重新确认后开始。"));
        }
        CdImageRequest request = CreateCdImageRequest(compositePath);
        bool cdExtra = request.MusicTracks is not null;
        string output = request.OutputPath;
        if (await _shell.RunImageJobAsync(
                cdExtra ? L.T("正在生成 CD-Extra 图片区段 ISO…")
                    : _state.HasCdFiles ? L.T("正在生成 CD 数据盘 ISO…") : L.T("正在生成 CD 音轨…"),
                output, (progress, token) => CdImageGenerator.Generate(request, progress, token), request.ToString()))
            _state.CdTrackPath = output;
    }

    /// <summary>The CD export request from the current state, validated: output path, music
    /// for CD-Extra and the optional measured session 2 start.</summary>
    internal CdImageRequest CreateCdImageRequest(string compositePath)
    {
        bool cdExtra = _state.CdExtraEnabled;
        string output = RequirePath(_state.CdOutputPath,
            cdExtra || _state.HasCdFiles ? L.T("请选择 CD ISO 输出位置。") : L.T("请选择 CD 音轨输出位置。"));
        if (cdExtra && !_state.HasCdMusic)
            throw new ArgumentException(L.T("CD-Extra 需要至少一首音乐：请在设计页添加音乐，或切换回“整盘图片”。"));
        long? measuredSession2 = null;
        if (cdExtra && !string.IsNullOrWhiteSpace(CdExtraSession2StartLba))
        {
            measuredSession2 = CdExtraLayout.TryParseSession2Start(CdExtraSession2StartLba, out long lba)
                ? lba
                : throw new ArgumentException(L.T("实测第 2 区段起点需要填写 LBA，即 cdrecord -msinfo 输出的第二个数。"));
        }
        CdDiscParameters parameters = ReadCdGeometry();
        return new CdImageRequest(compositePath, output, parameters, _state.Tone,
            _state.CdInterleave, _state.CdWriteCue, _state.CdDataDirectory.Trim(),
            _state.ResolveVolumeLabel(OpticalDiscFamily.CompactDisc),
            _state.CdFilesAtOuterRing,
            cdExtra ? CdMusicSources.ResolveAll(_state.CdMusicTracks) : null,
            measuredSession2);
    }

    private DiscImageResult ExportCdRgbk(string compositePath, string path, CdDiscParameters options, bool writeCue,
        IProgress<DiscJobProgress> progress, CancellationToken token)
    {
        string output = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(output)!;
        string staging = Path.Combine(directory, ".cd-rgbk-" + Guid.NewGuid().ToString("N"));
        string stagedWave = Path.Combine(staging, Path.GetFileName(output));
        Directory.CreateDirectory(staging);
        try
        {
            string status = L.T("CdRgbk.Generating");
            progress.Report(new("cd", "prepare", status));
            CdRgbkTrackExporter.ExportWave(compositePath, stagedWave, options, writeCue, value =>
                progress.Report(new("cd", "generate", status, value.Fraction,
                    value.CompletedBytes, value.TotalBytes, value.Elapsed)), token, publishedPath: output);
            token.ThrowIfCancellationRequested();
            CalibrationOutputPublisher.Publish(staging, directory);
            return new DiscImageResult(output);
        }
        finally
        {
            foreach (string file in new[] { stagedWave, stagedWave + ".json", Path.ChangeExtension(stagedWave, ".cue") })
                JobDiagnostics.TryCleanup(() => File.Delete(file), _shell.AppendLog, file);
            JobDiagnostics.TryCleanup(() => Directory.Delete(staging), _shell.AppendLog, staging);
        }
    }

    private async Task GenerateDvdAsync(string compositePath)
    {
        if (IsDvdRgbk)
        {
            DvdStreamingOptions rgbkOptions = DvdRgbkProject.ReadOptions(_shell.CurrentProject, _state);
            string raw = _state.DvdOutputPath.Trim();
            if (!IsDvdRgbkOutputPath(raw))
            {
                if (PickDvdRgbkOutput() is not string picked) return;
                if (!IsDvdRgbkOutputPath(picked))
                    throw new ArgumentException(L.T("DvdRgbk.RawPathRequired"));
                _state.DvdOutputPath = raw = picked;
            }

            DvdHybridStreamingPlan? plan = DvdRgbkProject.PrepareHybrid(rgbkOptions, _state);
            if (await _shell.RunImageJobAsync(L.T("DvdRgbk.Generating"), raw,
                    (progress, token) => ExportRgbk(compositePath, raw, rgbkOptions, plan, progress, token)))
                _state.DvdIsoPath = raw;
            return;
        }

        string output = RequirePath(_state.DvdOutputPath, L.T("请选择 DVD ISO 输出位置。"));
        DvdStreamingOptions options = new(
            checked((uint)ParameterParser.ParsePositiveLong(_state.DvdTotalSectors, L.T("总扇区数"))),
            ParameterParser.ParsePositiveDouble(_state.DvdInnerRadius, L.T("内半径")),
            ParameterParser.ParsePositiveDouble(_state.DvdOuterRadius, L.T("外半径")),
            PitchLinear: ParameterParser.ParseDouble(_state.DvdPitchLinear, L.T("相对一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(_state.DvdPitchQuadratic, L.T("相对二次项")),
            PitchCubic: ParameterParser.ParseDouble(_state.DvdPitchCubic, L.T("相对三次项")),
            UsableSectors: checked((uint)_state.GetUsableSectors(OpticalDiscFamily.Dvd)),
            Tone: _state.DvdTone,
            ReadCompatibility: _state.DvdReadCompatibility,
            ReadCompatibilityMode: _state.DvdReadCompatibilityMode);
        DvdImageRequest request = new(compositePath, output, options, _state.DvdDataDirectory.Trim(),
            _state.ResolveVolumeLabel(OpticalDiscFamily.Dvd),
            !string.IsNullOrWhiteSpace(_state.DvdDataDirectory) && _state.DvdFilesAtOuterRing);
        if (await _shell.RunImageJobAsync(L.T("正在生成 DVD ISO…"), output,
                (progress, token) => DvdImageGenerator.Generate(request, progress, token), request.ToString()))
            _state.DvdIsoPath = output;
    }

    private DiscImageResult ExportRgbk(string compositePath, string path, DvdStreamingOptions options,
        DvdHybridStreamingPlan? plan,
        IProgress<DiscJobProgress> progress, CancellationToken cancellationToken)
    {
        string outputPath = Path.GetFullPath(path);
        if (plan is not null && Iso9660ImageWriter.IsWithinDirectory(outputPath, plan.SourceDirectory))
            throw new ArgumentException(L.T("DvdRgbk.OutputInsideFileFolder"));
        string directory = Path.GetDirectoryName(outputPath)!;
        string staging = Path.Combine(directory, ".dvd-rgbk-" + Guid.NewGuid().ToString("N"));
        string temporaryPath = Path.Combine(staging, Path.GetFileName(outputPath));
        string temporaryMetadata = temporaryPath + ".json";
        Directory.CreateDirectory(staging);
        try
        {
            progress.Report(new("dvd", "prepare", L.T("DvdRgbk.Generating")));
            DvdStreamingSummary result;
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1_048_576, FileOptions.SequentialScan))
            {
                void Report(DvdStreamingProgress value) => progress.Report(new(
                    "dvd", "generate", L.T("DvdRgbk.Generating"), value.Fraction,
                    value.CompletedBytes, value.TotalBytes, value.Elapsed));
                result = plan is null
                    ? DvdRgbkStreamingGenerator.Generate(compositePath, output, options, Report, cancellationToken)
                    : DvdRgbkStreamingGenerator.GenerateHybrid(compositePath, output, options, plan, Report, cancellationToken);
            }

            var metadata = new
            {
                format = DvdImageMetadata.RgbkPayloadFormat,
                sourceImage = Path.GetFullPath(compositePath),
                startLba = plan?.DrawingStartLba ?? 0,
                fillSectors = plan?.DrawingSectors ?? result.Sectors,
                totalSectors = options.TotalSectors,
                sectorBytes = 2048,
                replayMedia = DvdRgbkStreamingGenerator.GetMediaKind(options) == DvdRgbkMediaKind.DvdR ? "dvd-r" : "dvd-rw",
                filesAtOuterRing = plan?.FilesAtOuterRing ?? false,
                iso = plan is null ? null : new
                {
                    mountableFilesystem = true,
                    plan.FileCount,
                    plan.FileBytes,
                    plan.MetadataEndLbaExclusive,
                    plan.FileDataStartLba,
                    dataEndLbaExclusive = plan.FilesystemEndLbaExclusive,
                },
                referenceIncidenceDegrees = DvdRgbkStreamingGenerator.ReferenceIncidenceDegrees,
                imageMapping = new
                {
                    options.TotalSectors,
                    options.InnerRadiusMm,
                    options.OuterRadiusMm,
                    options.ChannelBitLengthNm,
                    options.PitchLinear,
                    options.PitchQuadratic,
                    options.PitchCubic,
                    usableSectors = options.OutputSectors,
                },
            };
            File.WriteAllText(temporaryMetadata, JsonSerializer.Serialize(metadata, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
            }));
            cancellationToken.ThrowIfCancellationRequested();
            CalibrationOutputPublisher.Publish(staging, directory);
            return new DiscImageResult(outputPath);
        }
        finally
        {
            JobDiagnostics.TryCleanup(() => File.Delete(temporaryPath), _shell.AppendLog, temporaryPath);
            JobDiagnostics.TryCleanup(() => File.Delete(temporaryMetadata), _shell.AppendLog, temporaryMetadata);
            JobDiagnostics.TryCleanup(() => Directory.Delete(staging), _shell.AppendLog, staging);
        }
    }

    private async Task GenerateBluRayAsync(string compositePath)
    {
        string output = RequirePath(_state.BdOutputPath, L.T("请选择蓝光 ISO 输出位置。"));
        BluRayDiscParameters parameters = BluRayDiffractionProject.ReadParameters(_state);
        bool diffraction = IsBluRayDiffraction;
        double sourceRadius = diffraction ? BluRayDiffractionProject.ReadImageOuterRadius(_state, parameters) : 0;
        BluRayImageRequest request = new(compositePath, output, parameters, _state.BluRayTone,
            _state.BdInvertMapping, _state.BdDataDirectory.Trim(),
            _state.ResolveVolumeLabel(OpticalDiscFamily.BluRay),
            _state.HasBluRayFiles && _state.BdFilesAtOuterRing);
        if (await _shell.RunImageJobAsync(L.T(diffraction ? "ColorArtwork.BdGenerating" : "正在生成蓝光 ISO…"), output,
                (progress, token) => diffraction
                    ? BluRayImageGenerator.GenerateDiffraction(request,
                        (path, disc, ct) => BluRayCompositeLoader.LoadDiffraction(path, disc, sourceRadius, ct), progress, token)
                    : new BluRayImageGenerator(BluRayCompositeLoader.Load).Generate(request, progress, token), request.ToString()))
            _state.BdIsoPath = output;
    }

    private static string RequirePath(string raw, string message)
    {
        string value = raw.Trim();
        return value.Length == 0 ? throw new ArgumentException(message) : value;
    }
}
