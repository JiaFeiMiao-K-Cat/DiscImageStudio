using DiscImageStudio.Localization;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.BluRay;
using DiscImageStudio.Cd;
using DiscImageStudio.Dvd;
using DiscImageStudio.Core;
using DiscImageStudio.Services;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.ViewModels;

/// <summary>Design page state: the layer stack, the selection, the geometry snapshot the
/// canvas draws with, and the composite pipeline that turns layers into the source picture
/// the export/burn/preview pages consume. The tone panel uses interaction images.
/// Full-resolution artwork is prepared only when one of those pages requests it.</summary>
public partial class DesignViewModel : ObservableObject
{
    private const int PreviewCompositeSize = DesignProxyCache.PreviewSize;
    private static readonly TimeSpan CompositeDebounce = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan DataRegionDebounce = TimeSpan.FromMilliseconds(300);

    private readonly ShellViewModel _shell;
    private readonly DiscParametersState _state;
    private readonly DispatcherTimer _compositeTimer;
    private readonly DispatcherTimer _dataRegionTimer;
    private readonly InFlightTaskTracker _inFlightWork = new();
    private long _compositeRevision;
    private long _previewRenderSequence;
    private bool _initialPreview;
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _originalWarmup;
    internal Task FirstCanvasFrame { get; set; } = Task.CompletedTask;
    private readonly DesignArtworkCache _artworkCache = new();
    internal bool HasCachedArtwork => _artworkCache.HasCachedFrame;
    internal bool IsPreparingFirstPreview => _preview is null && (_compositeTimer.IsEnabled || _previewCancellation is not null)
        && Layers.Any(layer => layer.IsVisible && layer.HasImage);
    private RasterSource? _preview;

    private bool _suppressLayerEvents;
    private bool _windowClosed;
    private bool _isImportingImages;
    private int _importGeneration;
    private Task _activeImportTask = Task.CompletedTask;
    private long _dataRegionRevision;
    private bool _dataRegionRunning;
    private bool _dataRegionPending;

    public DesignViewModel(ShellViewModel shell, DiscParametersState state, Dispatcher dispatcher)
    {
        _shell = shell;
        _state = state;
        _compositeTimer = new DispatcherTimer { Interval = CompositeDebounce };
        _dataRegionTimer = new DispatcherTimer { Interval = DataRegionDebounce };
        _shell.PropertyChanged += Shell_PropertyChanged;
        _state.PropertyChanged += State_PropertyChanged;
        _compositeTimer.Tick += (_, _) =>
        {
            _compositeTimer.Stop();
            _ = _inFlightWork.Track(RenderPreviewCompositeCoreAsync(_initialPreview));
        };
        _dataRegionTimer.Tick += (_, _) =>
        {
            _dataRegionTimer.Stop();
            RecomputeDataRegion();
        };
        ImportImagesCommand = new AsyncRelayCommand(PickAndImportImagesAsync, CanImportImages);
        RemoveSelectedCommand = new RelayCommand(RemoveSelected, () => SelectedLayer is not null && !_shell.IsBusy);
        ToggleVisibilityCommand = new RelayCommand<DesignLayerViewModel>(layer =>
        {
            if (layer is not null)
            {
                layer.IsVisible = !layer.IsVisible;
            }
        });
        Layers.CollectionChanged += Layers_CollectionChanged;
        Tone = new ToneViewModel(shell, state, this);
        RefreshDataRegionText();
    }

    /// <summary>The right rail's tone module uses the interaction composite.</summary>
    public ToneViewModel Tone { get; }

    /// <summary>The design page itself builds its text from XAML; only the tone module and
    /// the overflow warning cache localized text.</summary>
    internal void Relocalize()
    {
        Tone.Relocalize();
        RefreshDataRegionText();
    }

    /// <summary>Disc files are shared with export, preview and burn; they are not image layers.</summary>
    public DiscParametersState State => _state;

    /// <summary>One occupied annulus in millimetres. The canvas draws every region as a
    /// theme-blue guide ring. All families use the real ISO/UDF layout planners and the
    /// usable (writable) sector count, so the regions are the fallback area the files may
    /// occupy: the preview page shows the actual dispersed placement.</summary>
    public sealed record DataRegionMm(double InnerRadiusMm, double OuterRadiusMm);

    /// <summary>Null while computing or when the family has no data folder. May hold several
    /// annuli: files at the outer ring still leave the filesystem metadata at the inner edge,
    /// and both zones are marked. The list updates only with layout inputs (files, disc
    /// parameters, ring choice) — never with picture edits — and is drawn on the canvas only,
    /// never into the composite.</summary>
    [ObservableProperty]
    private IReadOnlyList<DataRegionMm>? _dataRegions;

    /// <summary>True while the data does not fit the disc (the layout planner rejects it):
    /// the canvas stays empty and the "Disc files" panel shows the red warning instead of
    /// a ring.</summary>
    [ObservableProperty]
    private bool _dataRegionOverflow;

    [ObservableProperty]
    private string _dataRegionOverflowText = string.Empty;

    public RelayCommand BrowseDataCommand => _shell.Export.BrowseDataCommand;

    public ObservableCollection<DesignLayerViewModel> Layers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private DesignLayerViewModel? _selectedLayer;

    public bool HasLayers => Layers.Count > 0;

    /// <summary>Bumped on every design edit; lets callers (the burn confirmation) notice that
    /// the composed pixels changed even when the file path did not.</summary>
    public long CompositeRevision => _compositeRevision;

    /// <summary>Workspace navigation for the page header's "下一步" action.</summary>
    public IRelayCommand<Workspace> NavigateCommand => _shell.NavigateCommand;

    public bool HasSelection => SelectedLayer is not null;

    public IAsyncRelayCommand ImportImagesCommand { get; }

    internal Task ActiveImportTask => _activeImportTask;

    public RelayCommand RemoveSelectedCommand { get; }

    public RelayCommand<DesignLayerViewModel> ToggleVisibilityCommand { get; }

    /// <summary>Set by the shell when a project opens; the composite's target State path and
    /// the canvas mapping depend on the family.</summary>
    public OpticalDiscFamily Family { get; private set; } = OpticalDiscFamily.CompactDisc;

    public bool IsCd => Family == OpticalDiscFamily.CompactDisc;

    public bool IsDvd => Family == OpticalDiscFamily.Dvd;

    public bool IsBluRay => Family == OpticalDiscFamily.BluRay;

    /// <summary>Family chip in the page header.</summary>
    public string FamilyLabel => Family switch
    {
        OpticalDiscFamily.Dvd => "DVD",
        OpticalDiscFamily.BluRay => "BD",
        _ => "CD",
    };

    /// <summary>The artwork canvas ends at the last usable sector on the saved physical geometry.</summary>
    public double CanvasOuterRadiusMm => ContentOuterRadiusMm;

    // Geometry snapshot: parsed from State with last-valid-value fallback so the canvas and
    // composer keep working while a field is mid-edit.
    public double DiscRadiusMm { get; private set; } = DiscPhysicalSize.StandardRadiusMm;
    public double ContentInnerRadiusMm { get; private set; } = 24.5;
    public double ContentOuterRadiusMm { get; private set; } = 56.8;

    /// <summary>User-visible edits (layer changes, structural changes). Marks the project dirty.</summary>
    public event Action? DesignEdited;

    /// <summary>Anything the canvas draws changed (edits, selection, geometry).</summary>
    public event Action? CanvasChanged;

    /// <summary>The debounced preview composite finished. Null clears the State source path
    /// (no visible layers). The shell performs the State write so dirty marking stays in one place.</summary>
    public event Action<string?>? CompositeRendered;

    private void Layers_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        CancelOriginalWarmup();
        OnPropertyChanged(nameof(HasLayers));
        if (!_suppressLayerEvents)
        {
            DesignEdited?.Invoke();
            CanvasChanged?.Invoke();
            NotifySelectionCommands();
            ScheduleComposite();
        }
    }

    private void SubscribeLayer(DesignLayerViewModel layer)
    {
        layer.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not string propertyName)
            {
                return;
            }

            if (propertyName is nameof(DesignLayerViewModel.IsVisible) or nameof(DesignLayerViewModel.ImagePath))
                CancelOriginalWarmup();

            // Selection-independent visuals always repaint the canvas.
            CanvasChanged?.Invoke();
            if (propertyName is nameof(DesignLayerViewModel.TranslateXMm)
                or nameof(DesignLayerViewModel.TranslateYMm)
                or nameof(DesignLayerViewModel.RotationDeg)
                or nameof(DesignLayerViewModel.Scale)
                or nameof(DesignLayerViewModel.IsVisible)
                or nameof(DesignLayerViewModel.Name)
                or nameof(DesignLayerViewModel.ImagePath))
            {
                if (!_suppressLayerEvents)
                {
                    DesignEdited?.Invoke();
                    ScheduleComposite();
                    NotifySelectionCommands();
                }
            }
        };
    }

    private void NotifySelectionCommands()
    {
        RemoveSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedLayerChanged(DesignLayerViewModel? value)
    {
        // Selection changes decide the delete command's CanExecute, so it must be re-queried
        // here: no collection change fires for a pure selection move, and the context menu
        // would otherwise sit stale until the next incidental command-manager pass.
        NotifySelectionCommands();
        CanvasChanged?.Invoke();
    }

    // ---- Layer operations ----

    private bool CanImportImages() => !_shell.IsBusy && !_isImportingImages;

    private async Task PickAndImportImagesAsync()
    {
        if (!CanImportImages())
        {
            return;
        }

        string[]? picked = _shell.Dialogs?.PickImages();
        if (picked is null || picked.Length == 0)
        {
            return;
        }

        await ImportImagesAsync(picked);
    }

    /// <summary>Imports files from either the picker or an external file drop off the UI thread.</summary>
    public Task ImportImagesAsync(IEnumerable<string> paths)
    {
        if (!CanImportImages())
        {
            return Task.CompletedTask;
        }

        string[] requestedPaths = paths.ToArray();
        if (requestedPaths.Length == 0)
        {
            return Task.CompletedTask;
        }

        Task task = ImportImagesCoreAsync(requestedPaths);
        _activeImportTask = task;
        return task;
    }

    private async Task ImportImagesCoreAsync(string[] requestedPaths)
    {
        int generation = _importGeneration;
        // Fit rule uses the content ring captured now; edits to geometry do not re-fit.
        double contentOuterRadiusMm = ContentOuterRadiusMm;
        _isImportingImages = true;
        ImportImagesCommand.NotifyCanExecuteChanged();
        try
        {
            Dictionary<string, (ImageSource? Image, ImageSource? Thumbnail)> decoded =
                await DecodePathsAsync(requestedPaths);
            if (generation != _importGeneration || _shell.IsBusy)
            {
                return;
            }

            DesignLayerViewModel? firstAdded = null;
            List<string> failed = [];
            foreach (string path in requestedPaths)
            {
                DesignLayerViewModel layer = new()
                {
                    ImagePath = path,
                    Name = Path.GetFileName(path),
                };
                (ImageSource? Image, ImageSource? Thumbnail)? preloaded =
                    decoded.TryGetValue(path, out (ImageSource? Image, ImageSource? Thumbnail) cached)
                        ? cached
                        : null;
                if (!layer.LoadImage(contentOuterRadiusMm, preloaded))
                {
                    failed.Add(path);
                    continue;
                }

                SubscribeLayer(layer);
                Layers.Insert(0, layer); // new layers land on top
                firstAdded ??= layer;
            }

            if (firstAdded is not null)
            {
                SelectedLayer = firstAdded;
                ScheduleInitialPreview();
            }

            if (failed.Count > 0)
            {
                _shell.ShowToast(
                    L.T("图片无法导入"),
                    string.Join("\n", failed),
                    ToastKind.Warning);
            }
        }
        finally
        {
            _isImportingImages = false;
            ImportImagesCommand.NotifyCanExecuteChanged();
        }
    }

    private void RemoveSelected()
    {
        if (SelectedLayer is not DesignLayerViewModel layer)
        {
            return;
        }

        int index = Layers.IndexOf(layer);
        Layers.Remove(layer);
        SelectedLayer = Layers.Count == 0
            ? null
            : Layers[Math.Min(index, Layers.Count - 1)];
    }

    /// <summary>Moves a layer to an insertion slot expressed in the list's pre-drag order. The
    /// slot counts the gaps between rows (0 before the first row, Count after the last), so a
    /// drop below the source lands one position earlier once that row itself leaves the
    /// sequence.</summary>
    public void MoveLayer(DesignLayerViewModel layer, int slotIndex)
    {
        if (_shell.IsBusy)
        {
            return;
        }

        int from = Layers.IndexOf(layer);
        if (from < 0)
        {
            return;
        }

        int target = slotIndex > from ? slotIndex - 1 : slotIndex;
        target = Math.Clamp(target, 0, Layers.Count - 1);
        if (target == from)
        {
            return;
        }

        Layers.Move(from, target);
        SelectedLayer = layer;
    }

    // ---- Geometry snapshot ----

    /// <summary>Re-reads the radii from State and refreshes the canvas mapping. Called by the
    /// shell when geometry-affecting State properties change.</summary>
    public void RefreshGeometry()
    {
        double previousRadius = ContentOuterRadiusMm;
        (string innerText, string outerText, double defaultInner, double defaultOuter) = Family switch
        {
            OpticalDiscFamily.Dvd => (_state.DvdInnerRadius, _state.DvdOuterRadius, 24.0, 58.0),
            OpticalDiscFamily.BluRay => (_state.BdInnerRadius, _state.BdOuterRadius, 24.0, 58.0),
            _ => (_state.CdInnerRadius, _state.CdOuterRadius, 24.5, 56.8),
        };
        ContentInnerRadiusMm = ParseMm(innerText, defaultInner);
        ContentOuterRadiusMm = ParseMm(outerText, defaultOuter);
        if (ContentOuterRadiusMm <= ContentInnerRadiusMm)
        {
            ContentOuterRadiusMm = defaultOuter;
        }

        DiscRadiusMm = DiscPhysicalSize.RadiusMm(ContentOuterRadiusMm);

        // The physical track still spans the saved geometry. Only the writable
        // portion is shown as the artwork canvas and used as the source-image scale.
        try
        {
            long usable = _state.GetUsableSectors(Family);
            ContentOuterRadiusMm = Family switch
            {
                OpticalDiscFamily.Dvd => new DvdStreamingOptions(
                    checked((uint)ParameterParser.ParsePositiveLong(_state.DvdTotalSectors, "Total sectors")),
                    ContentInnerRadiusMm, ContentOuterRadiusMm,
                    PitchLinear: ParameterParser.ParseDouble(_state.DvdPitchLinear, "Pitch"),
                    PitchQuadratic: ParameterParser.ParseDouble(_state.DvdPitchQuadratic, "Pitch"),
                    PitchCubic: ParameterParser.ParseDouble(_state.DvdPitchCubic, "Pitch"),
                    UsableSectors: checked((uint)usable)).OutputOuterRadiusMm,
                OpticalDiscFamily.BluRay => new BluRayDiscParameters(
                    checked((uint)ParameterParser.ParsePositiveLong(_state.BdTotalSectors, "Total sectors")), 1,
                    ContentInnerRadiusMm, ContentOuterRadiusMm,
                    PitchLinear: ParameterParser.ParseDouble(_state.BdPitchLinear, "Pitch"),
                    PitchQuadratic: ParameterParser.ParseDouble(_state.BdPitchQuadratic, "Pitch"),
                    PitchCubic: ParameterParser.ParseDouble(_state.BdPitchCubic, "Pitch"),
                    UsableSectors: checked((uint)usable)).OutputOuterRadiusMm,
                _ => new CdDiscParameters(ContentInnerRadiusMm, ContentOuterRadiusMm,
                    ParameterParser.ParsePositiveLong(_state.CdSectors, "Total sectors"),
                    PitchLinear: ParameterParser.ParseDouble(_state.CdPitchLinear, "Pitch"),
                    PitchQuadratic: ParameterParser.ParseDouble(_state.CdPitchQuadratic, "Pitch"),
                    PitchCubic: ParameterParser.ParseDouble(_state.CdPitchCubic, "Pitch"),
                    UsableSectors: usable).OutputOuterRadiusMm,
            };
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            // Fields can be temporarily incomplete while a project or preset is applied.
        }
        OnPropertyChanged(nameof(DiscRadiusMm));
        OnPropertyChanged(nameof(CanvasOuterRadiusMm));
        CanvasChanged?.Invoke();
        // Projection settings alone do not change the physical artwork.
        if (previousRadius != ContentOuterRadiusMm)
            ScheduleComposite();
    }

    public void SetDiscFamily(OpticalDiscFamily family)
    {
        bool changed = Family != family;
        Family = family;
        OnPropertyChanged(nameof(Family));
        OnPropertyChanged(nameof(IsCd));
        OnPropertyChanged(nameof(IsDvd));
        OnPropertyChanged(nameof(IsBluRay));
        OnPropertyChanged(nameof(FamilyLabel));
        OnPropertyChanged(nameof(CanvasOuterRadiusMm));
        // The previous family's rings describe a different disc: drop them before the new
        // plan lands, then plan immediately because every input just changed.
        DataRegions = null;
        DataRegionOverflow = false;
        DataRegionOverflowText = string.Empty;
        long revision = CompositeRevision;
        RefreshGeometry();
        if (changed && revision == CompositeRevision && HasLayers)
            ScheduleComposite();
        _dataRegionTimer.Stop();
        RecomputeDataRegion();
    }

    /// <summary>The overflow warning is the only localized guide text; refresh it on language
    /// changes.</summary>
    private void RefreshDataRegionText()
    {
        if (DataRegionOverflow)
        {
            DataRegionOverflowText = L.T("Xaml.DataRegionOverflow");
        }
    }

    // ---- Data region guide ----

    private void Shell_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.IsBusy))
        {
            // The toolkit command keeps its last queried state; without this the import
            // button stays enabled while a job holds the shell.
            ImportImagesCommand.NotifyCanExecuteChanged();
            return;
        }

        if (e.PropertyName is nameof(ShellViewModel.IsProjectOpen)
            or nameof(ShellViewModel.CurrentProject))
        {
            ScheduleDataRegion();
        }
    }

    private void State_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiscParametersState.GenerationCanvasSize))
            _artworkCache.Invalidate();
        if (e.PropertyName is
            nameof(DiscParametersState.CdDataDirectory) or nameof(DiscParametersState.CdVolumeLabel)
            or nameof(DiscParametersState.CdFilesAtOuterRing)
            or nameof(DiscParametersState.CdOuterRingBleed)
            or nameof(DiscParametersState.CdInnerRadius) or nameof(DiscParametersState.CdOuterRadius)
            or nameof(DiscParametersState.CdSectors) or nameof(DiscParametersState.CdUsableSectors)
            or nameof(DiscParametersState.CdPitchLinear) or nameof(DiscParametersState.CdPitchQuadratic)
            or nameof(DiscParametersState.CdPitchCubic)
            or nameof(DiscParametersState.DvdDataDirectory) or nameof(DiscParametersState.DvdVolumeLabel)
            or nameof(DiscParametersState.DvdFilesAtOuterRing)
            or nameof(DiscParametersState.DvdOuterRingBleed) or nameof(DiscParametersState.DvdUseRgbk)
            or nameof(DiscParametersState.DvdTotalSectors) or nameof(DiscParametersState.DvdUsableSectors)
            or nameof(DiscParametersState.DvdInnerRadius) or nameof(DiscParametersState.DvdOuterRadius)
            or nameof(DiscParametersState.DvdPitchLinear) or nameof(DiscParametersState.DvdPitchQuadratic)
            or nameof(DiscParametersState.DvdPitchCubic)
            or nameof(DiscParametersState.BdDataDirectory) or nameof(DiscParametersState.BdVolumeLabel)
            or nameof(DiscParametersState.BdFilesAtOuterRing)
            or nameof(DiscParametersState.BdOuterRingBleed)
            or nameof(DiscParametersState.BdTotalSectors) or nameof(DiscParametersState.BdUsableSectors)
            or nameof(DiscParametersState.BdInnerRadius) or nameof(DiscParametersState.BdOuterRadius)
            or nameof(DiscParametersState.BdPitchLinear) or nameof(DiscParametersState.BdPitchQuadratic)
            or nameof(DiscParametersState.BdPitchCubic))
        {
            ScheduleDataRegion();
        }
    }

    /// <summary>Coalesces rapid field edits (typing a radius) into one folder scan. Layout
    /// inputs only: picture edits never retrigger the guide.</summary>
    private void ScheduleDataRegion()
    {
        if (_windowClosed)
        {
            return;
        }

        _dataRegionTimer.Stop();
        _dataRegionTimer.Start();
    }

    /// <summary>Recomputes the layout off the UI thread (the plans scan the folder), one
    /// scan at a time; inputs are captured on the UI thread and superseded runs are dropped
    /// by revision. The result feeds both the always-visible canvas guide and the capacity
    /// verdict, and is never drawn into the composite.</summary>
    private void RecomputeDataRegion()
    {
        if (_windowClosed)
        {
            return;
        }

        _dataRegionRevision++;
        if (_dataRegionRunning)
        {
            _dataRegionPending = true;
            return;
        }

        _ = _inFlightWork.Track(RunDataRegionAsync());
    }

    private async Task RunDataRegionAsync()
    {
        _dataRegionRunning = true;
        try
        {
            do
            {
                _dataRegionPending = false;
                long revision = _dataRegionRevision;
                DataRegionInputs? inputs = null;
                try
                {
                    inputs = CaptureDataRegionInputs();
                }
                catch (Exception exception) when (exception is FormatException
                                                      or OverflowException
                                                      or ArgumentException)
                {
                    // Fields are temporarily incomplete while a project or preset is applied.
                }

                IReadOnlyList<DataRegionMm>? regions = null;
                bool overflow = false;
                if (inputs is not null)
                {
                    try
                    {
                        regions = await StaWorker.RunAsync(() => DataRegionPlanner.Compute(inputs));
                    }
                    catch (DataRegionCapacityException)
                    {
                        overflow = true;
                    }
                    catch
                    {
                        // A missing folder or invalid geometry hides the guide silently.
                    }
                }

                if (_windowClosed)
                {
                    return;
                }

                if (revision != _dataRegionRevision)
                {
                    _dataRegionPending = true;
                    continue;
                }

                DataRegions = regions;
                DataRegionOverflow = overflow;
                DataRegionOverflowText = overflow ? L.T("Xaml.DataRegionOverflow") : string.Empty;
                CanvasChanged?.Invoke();
            }
            while (_dataRegionPending && !_windowClosed);
        }
        finally
        {
            _dataRegionRunning = false;
        }
    }

    /// <summary>Snapshot of every layout input, read on the UI thread so the worker never
    /// touches the parameter state.</summary>
    private DataRegionInputs CaptureDataRegionInputs()
    {
        string directory, label, totalText, innerText, outerText;
        string pitchLinear, pitchQuadratic, pitchCubic;
        bool filesAtOuterRing;
        switch (Family)
        {
            case OpticalDiscFamily.Dvd:
                directory = _state.DvdDataDirectory;
                label = _state.DvdVolumeLabel;
                totalText = _state.DvdTotalSectors;
                innerText = _state.DvdInnerRadius;
                outerText = _state.DvdOuterRadius;
                pitchLinear = _state.DvdPitchLinear;
                pitchQuadratic = _state.DvdPitchQuadratic;
                pitchCubic = _state.DvdPitchCubic;
                filesAtOuterRing = _state.DvdFilesAtOuterRing;
                break;
            case OpticalDiscFamily.BluRay:
                directory = _state.BdDataDirectory;
                label = _state.BdVolumeLabel;
                totalText = _state.BdTotalSectors;
                innerText = _state.BdInnerRadius;
                outerText = _state.BdOuterRadius;
                pitchLinear = _state.BdPitchLinear;
                pitchQuadratic = _state.BdPitchQuadratic;
                pitchCubic = _state.BdPitchCubic;
                filesAtOuterRing = _state.BdFilesAtOuterRing;
                break;
            default:
                directory = _state.CdDataDirectory;
                label = _state.CdVolumeLabel;
                totalText = _state.CdSectors;
                innerText = _state.CdInnerRadius;
                outerText = _state.CdOuterRadius;
                pitchLinear = _state.CdPitchLinear;
                pitchQuadratic = _state.CdPitchQuadratic;
                pitchCubic = _state.CdPitchCubic;
                filesAtOuterRing = _state.CdFilesAtOuterRing;
                break;
        }

        (string innerPrompt, string outerPrompt) = Family switch
        {
            OpticalDiscFamily.Dvd => ("内半径", "外半径"),
            OpticalDiscFamily.BluRay => ("蓝光内半径", "蓝光外半径"),
            _ => ("内半径", "外半径"),
        };
        string directoryPath = directory.Trim();
        long totalSectors = ParameterParser.ParsePositiveLong(totalText, L.T("总扇区数"));
        return new DataRegionInputs(
            Family,
            directoryPath,
            string.IsNullOrWhiteSpace(label) ? Family switch
            {
                OpticalDiscFamily.Dvd => "DISC_IMAGE",
                OpticalDiscFamily.BluRay => "BD_IMAGE",
                _ => "CD_IMAGE",
            } : label.Trim(),
            FilesAtOuterRing: directoryPath.Length > 0 && filesAtOuterRing,
            totalSectors,
            // The guide must plan with the same capacity the export writes: the outer-ring
            // bleed cap is part of the resolved limit, not a separate drawing-only rule.
            _state.GetUsableSectors(Family),
            ParameterParser.ParsePositiveDouble(innerText, L.T(innerPrompt)),
            ParameterParser.ParsePositiveDouble(outerText, L.T(outerPrompt)),
            ParameterParser.ParseDouble(pitchLinear, L.T("相对一次项")),
            ParameterParser.ParseDouble(pitchQuadratic, L.T("相对二次项")),
            ParameterParser.ParseDouble(pitchCubic, L.T("相对三次项")));
    }

    private static double ParseMm(string raw, double fallback)
        => double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value) && value > 0
            ? value
            : double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                && double.IsFinite(value) && value > 0
                ? value
                : fallback;

    // ---- Project load / capture ----

    /// <summary>Decodes a project's layer images off the UI thread, ahead of
    /// <see cref="LoadLayers"/>. Decode distinct paths once, in parallel, and derive
    /// the layer thumbnails from the same images. The result belongs to the
    /// caller: keeping it off this view model means a superseded open cannot leak its images
    /// into the next project.</summary>
    public Task<Dictionary<string, (ImageSource? Image, ImageSource? Thumbnail)>> PreloadLayerImagesAsync(
        IReadOnlyList<ProjectLayer> layers)
        => DecodePathsAsync(layers.Select(layer => layer.ImagePath));

    private static async Task<Dictionary<string, (ImageSource? Image, ImageSource? Thumbnail)>> DecodePathsAsync(
        IEnumerable<string> rawPaths)
    {
        string[] paths = rawPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            return [];
        }

        return await Task.Run(() =>
        {
            Dictionary<string, (ImageSource? Image, ImageSource? Thumbnail)> map =
                new(StringComparer.OrdinalIgnoreCase);
            object gate = new();
            Parallel.ForEach(
                paths,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) },
                path =>
                {
                    ImageSource? image = DesignComposer.DecodeFrozenImage(path, warmOriginal: paths.Length == 1);
                    ImageSource? thumbnail = DesignComposer.CreateThumbnail(image);
                    (ImageSource? Image, ImageSource? Thumbnail) entry = (image, thumbnail);
                    lock (gate)
                    {
                        map[path] = entry;
                    }
                });
            return map;
        });
    }

    public void LoadLayers(
        IReadOnlyList<ProjectLayer> layers,
        IReadOnlyDictionary<string, (ImageSource? Image, ImageSource? Thumbnail)>? preloadedImages = null)
    {
        _importGeneration++;
        _suppressLayerEvents = true;
        try
        {
            SelectedLayer = null;
            Layers.Clear();
            List<string> unreadable = [];
            // Stored bottom-first so reopening reproduces the exact z-order; the panel and
            // composer expect topmost-first, so the load reverses.
            foreach (ProjectLayer layer in layers.AsEnumerable().Reverse())
            {
                DesignLayerViewModel viewModel = new()
                {
                    Id = layer.Id,
                    Name = layer.Name,
                    ImagePath = layer.ImagePath,
                    IsVisible = layer.Visible,
                    TranslateXMm = layer.TranslateXMm,
                    TranslateYMm = layer.TranslateYMm,
                    RotationDeg = layer.RotationDeg,
                    Scale = layer.Scale,
                };
                (ImageSource? Image, ImageSource? Thumbnail)? preloaded = null;
                if (layer.ImagePath is { Length: > 0 } path
                    && preloadedImages is not null
                    && preloadedImages.TryGetValue(path, out (ImageSource? Image, ImageSource? Thumbnail) cached))
                {
                    preloaded = cached;
                }

                if (viewModel.LoadImage(ContentOuterRadiusMm, preloaded))
                {
                    SubscribeLayer(viewModel);
                    Layers.Add(viewModel);
                }
                else
                {
                    unreadable.Add(layer.ImagePath);
                }
            }

            if (unreadable.Count > 0)
            {
                _shell.ShowToast(
                    L.T("部分图层图片无法读取"),
                    string.Join("\n", unreadable),
                    ToastKind.Warning);
            }
        }
        finally
        {
            _suppressLayerEvents = false;
        }

        // Opening a project lands on the top layer instead of an empty property panel: the
        // panel is the page's main editor, so it should already show something to edit.
        SelectedLayer ??= Layers.FirstOrDefault();
        OnPropertyChanged(nameof(HasLayers));
        CanvasChanged?.Invoke();
        ScheduleInitialPreview();
    }

    public void ClearLayers()
    {
        _importGeneration++;
        _suppressLayerEvents = true;
        try
        {
            SelectedLayer = null;
            Layers.Clear();
        }
        finally
        {
            _suppressLayerEvents = false;
        }

        _compositeRevision++;
        _previewCancellation?.Cancel();
        _compositeTimer.Stop();
        OnPropertyChanged(nameof(HasLayers));
        CanvasChanged?.Invoke();
        _preview = null;
        _artworkCache.Invalidate();
        CompositeRendered?.Invoke(null);
    }

    internal void OnWindowClosed()
    {
        _windowClosed = true;
        CancelOriginalWarmup();
        _compositeRevision++;
        _previewCancellation?.Cancel();
        _dataRegionRevision++;
        _dataRegionPending = false;
        _compositeTimer.Stop();
        _dataRegionTimer.Stop();
        Tone.OnWindowClosed();
        _preview = null;
        _artworkCache.Invalidate();
    }

    internal Task WaitForPendingWorkAsync()
        => Task.WhenAll(_inFlightWork.WaitForAllAsync(), Tone.WaitForPendingRendersAsync(),
            _artworkCache.WaitForPendingWorkAsync());

    /// <summary>Stored bottom-first; panel order is the reverse. Rebase each scale onto
    /// the current canvas diameter so reopening preserves its physical size after
    /// geometry or usable-capacity edits, without changing the live layer.</summary>
    public IReadOnlyList<ProjectLayer> CaptureLayers()
        => Layers
            .AsEnumerable()
            .Reverse()
            .Select(layer => new ProjectLayer(
                layer.Id,
                layer.Name,
                layer.ImagePath,
                layer.IsVisible,
                layer.TranslateXMm,
                layer.TranslateYMm,
                layer.RotationDeg,
                layer.Scale * (Math.Max(layer.BaseWidthMm, layer.BaseHeightMm) / (2 * ContentOuterRadiusMm))))
            .ToList();

    // ---- Composite pipeline ----

    internal void OnSamplingChanged()
    {
        if (HasLayers)
            ScheduleComposite();
        CanvasChanged?.Invoke();
    }

    // Opening a project or finishing an import is already a complete batch.
    // Use the next dispatcher tick so workspace and layer changes finish first.
    private void ScheduleInitialPreview()
    {
        if (!_windowClosed && Layers.Count == 1 && Layers[0] is { IsVisible: true, Image: BitmapSource proxy })
        {
            CancelOriginalWarmup();
            _originalWarmup = new CancellationTokenSource();
            _ = _inFlightWork.Track(DesignComposer.WarmCachedOriginalAsync(proxy, _originalWarmup.Token));
        }
        SchedulePreview(initial: true);
    }

    private void CancelOriginalWarmup()
    {
        _originalWarmup?.Cancel();
        _originalWarmup?.Dispose();
        _originalWarmup = null;
    }

    public void ScheduleComposite() => SchedulePreview(initial: false);

    private void SchedulePreview(bool initial)
    {
        if (_windowClosed)
        {
            return;
        }

        _compositeRevision++;
        _previewCancellation?.Cancel();
        _artworkCache.Invalidate();
        Tone?.InvalidateComposite();
        _initialPreview = initial;
        _compositeTimer.Stop();
        _compositeTimer.Interval = initial ? TimeSpan.Zero : CompositeDebounce;
        _compositeTimer.Start();
    }

    internal List<DesignLayerRenderItem> BuildRenderItems(bool useOriginalBitmaps = false)
    {
        List<DesignLayerRenderItem> items = [];
        foreach (DesignLayerViewModel layer in Layers)
        {
            if (layer.IsVisible && layer.HasImage)
            {
                items.Add(new DesignLayerRenderItem(
                    layer.Image!,
                    layer.BaseWidthMm,
                    layer.BaseHeightMm,
                    layer.TranslateXMm,
                    layer.TranslateYMm,
                    layer.RotationDeg,
                    layer.Scale)
                {
                    OriginalPath = useOriginalBitmaps ? layer.ImagePath : null,
                    UseNearestNeighbor = _state.UseNearestNeighbor,
                });
            }
        }

        return items;
    }

    private static string GetFamilyCacheTag(OpticalDiscFamily family) => family switch
    {
        OpticalDiscFamily.Dvd => "dvd",
        OpticalDiscFamily.BluRay => "bd",
        _ => "cd",
    };

    // The tone panel captures the interaction frame before leaving the dispatcher.
    // Live preview may project it temporarily while the full-resolution source renders.
    internal RasterSource PreviewSource(string path) =>
        _preview is { } current && current.Path == path ? current : new RasterSource(path);

    internal Task RenderPreviewCompositeAsync()
        => _inFlightWork.Track(RenderPreviewCompositeCoreAsync(initial: false));

    private async Task RenderPreviewCompositeCoreAsync(bool initial)
    {
        if (_windowClosed)
            return;

        long revision = _compositeRevision;
        long sequence = ++_previewRenderSequence;
        _previewCancellation?.Cancel();
        var items = BuildRenderItems();
        double radius = CanvasOuterRadiusMm;
        RasterSource? next = null;
        if (items.Count > 0)
        {
            using var cancellation = new CancellationTokenSource();
            _previewCancellation = cancellation;
            var token = cancellation.Token;
            try
            {
                string name = $"design-composite-{GetFamilyCacheTag(Family)}-{sequence}.bgra";
                BgraRaster frame = await StaWorker.RunAsync(() => initial
                    ? DesignComposer.RenderInitialPreview(items, radius, PreviewCompositeSize, token)
                    : DesignComposer.RenderTone(items, radius, PreviewCompositeSize, token));
                next = new RasterSource(name, frame);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                if (!_windowClosed && revision == _compositeRevision && sequence == _previewRenderSequence)
                {
                    _shell.AppendLog(JobDiagnostics.FormatLog(L.T("设计合成失败"), exception));
                    _shell.ShowToast(L.T("设计合成失败"), L.Error(exception), ToastKind.Error);
                }
                return;
            }
            finally
            {
                if (ReferenceEquals(_previewCancellation, cancellation))
                    _previewCancellation = null;
            }
        }

        if (_windowClosed || revision != _compositeRevision || sequence != _previewRenderSequence)
            return;

        _preview = next;
        CompositeRendered?.Invoke(next?.Path);
    }

    // Logical source name for job diagnostics and metadata. No cache file is created.
    internal string GetExportCompositeName()
    {
        if (!HasLayers)
            throw new ArgumentException(L.T("请先在设计页导入图片。"));

        return $"design-composite-{GetFamilyCacheTag(Family)}-export-{_state.GenerationCanvasSize}.bgra";
    }

    // Only the current design identifier maps to the shared full-resolution source.
    // Direct file inputs keep their original loader and size limits.
    internal Task<RasterSource> EnsurePreviewCompositeAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return _preview is { } current && current.Path == path
            ? EnsureExportCompositeAsync(token)
            : Task.FromResult(new RasterSource(path));
    }

    internal async Task<RasterSource> EnsureExportCompositeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_windowClosed)
            throw new InvalidOperationException(L.T("设计合成失败"));

        string name = GetExportCompositeName();
        long revision = _compositeRevision;
        int size = _state.GenerationCanvasSize;
        var items = BuildRenderItems(useOriginalBitmaps: true);
        RasterSource source = await _artworkCache.GetAsync(name, revision, items, CanvasOuterRadiusMm,
            size, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_windowClosed || revision != _compositeRevision || size != _state.GenerationCanvasSize)
            throw new InvalidOperationException(L.T("设计合成失败"));
        return source;
    }

    /// <summary>Renders a small square thumbnail for the project file. Returns null when
    /// there is nothing to show.</summary>
    public async Task<string?> RenderThumbnailAsync()
    {
        if (!HasLayers)
        {
            return null;
        }

        string? outputPath = null;
        try
        {
            List<DesignLayerRenderItem> items = BuildRenderItems();
            double radius = CanvasOuterRadiusMm;
            outputPath = TempFiles.GetCacheFilePath("design-thumbnail.png");
            await StaWorker.RunAsync(() =>
            {
                DesignComposer.Render(items, radius, ProjectDocument.ThumbnailDecodeSize, outputPath);
                return 0;
            });
            return Convert.ToBase64String(await File.ReadAllBytesAsync(outputPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _shell.AppendLog(JobDiagnostics.FormatLog($"生成可选工程缩略图：{outputPath}", exception, warning: true));
            return null;
        }
    }
}
