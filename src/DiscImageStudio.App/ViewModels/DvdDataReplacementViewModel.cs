using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;

namespace DiscImageStudio.ViewModels;

public partial class DvdDataReplacementViewModel : ObservableObject
{
    private const string IsoFilter = "ISO 镜像|*.iso|所有文件|*.*";
    private readonly ShellViewModel _shell;

    internal DvdDataReplacementViewModel(ShellViewModel shell)
    {
        _shell = shell;
        _shell.BusyChanged += () => OnPropertyChanged(nameof(CanEdit));
    }

    public bool CanEdit => !_shell.IsBusy;
    public bool UsesCustomGranularity => PlacementIndex != (int)DvdDataPlacement.WhiteSlots;
    public bool HasComparison => AfterImage is not null;
    public bool HasDifference => DifferenceImage is not null;
    public BitmapSource? ComparedImage => ShowDifference && HasDifference ? DifferenceImage : AfterImage;
    public IEnumerable<string> AdditionalFileNames => AdditionalFiles.Select(Path.GetFileName).OfType<string>();

    [ObservableProperty] private string _sourceIso = string.Empty;
    [ObservableProperty] private string _outputIso = string.Empty;
    [ObservableProperty] private string _payload = string.Empty;
    [ObservableProperty] private string _readerPath = string.Empty;
    [ObservableProperty] private string _fragmentSize = "2048";
    [ObservableProperty] private int _placementIndex;
    [ObservableProperty] private int _readProtectionIndex;
    [ObservableProperty] private bool _crossSector;
    [ObservableProperty] private bool _showDifference;
    [ObservableProperty] private double _comparisonSize = 300;
    [ObservableProperty] private string[] _additionalFiles = [];
    [ObservableProperty] private BitmapSource? _beforeImage;
    [ObservableProperty] private BitmapSource? _afterImage;
    [ObservableProperty] private BitmapSource? _differenceImage;

    partial void OnPlacementIndexChanged(int value) => OnPropertyChanged(nameof(UsesCustomGranularity));
    partial void OnSourceIsoChanged(string value) => ClearComparison();
    partial void OnOutputIsoChanged(string value) => ClearComparison();
    partial void OnShowDifferenceChanged(bool value) => OnPropertyChanged(nameof(ComparedImage));
    partial void OnAfterImageChanged(BitmapSource? value)
    {
        OnPropertyChanged(nameof(HasComparison));
        OnPropertyChanged(nameof(ComparedImage));
    }
    partial void OnDifferenceImageChanged(BitmapSource? value)
    {
        OnPropertyChanged(nameof(HasDifference));
        OnPropertyChanged(nameof(ComparedImage));
    }
    partial void OnAdditionalFilesChanged(string[] value) => OnPropertyChanged(nameof(AdditionalFileNames));

    [RelayCommand]
    private void BrowseSource()
    {
        if (_shell.Dialogs?.PickOpen(L.T("DvdReplace.Source"), L.T(IsoFilter)) is string path)
            SourceIso = path;
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        if (_shell.Dialogs?.PickSave(L.T(IsoFilter), ".iso", "dvd-data.iso") is string path)
            OutputIso = path;
    }

    [RelayCommand]
    private void BrowseCompleted()
    {
        if (_shell.Dialogs?.PickOpen(L.T("DvdReplace.Output"), L.T(IsoFilter)) is string path)
            OutputIso = path;
    }

    [RelayCommand]
    private void UseLastExport()
    {
        if (File.Exists(_shell.State.DvdOutputPath))
            SourceIso = _shell.State.DvdOutputPath;
        else
            _shell.ShowToast(L.T("操作未执行"), L.T("DvdReplace.NoExport"), ToastKind.Info);
    }

    [RelayCommand]
    private void BrowsePayload()
    {
        if (_shell.Dialogs?.PickOpen(L.T("DvdReplace.Payload"), L.T("DvdReplace.AllFiles")) is string path)
            Payload = path;
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_shell.Dialogs?.PickFolder(L.T("DvdReplace.Payload")) is string path)
            Payload = path;
    }

    [RelayCommand]
    private void AddFiles()
    {
        if (_shell.Dialogs?.PickFiles(L.T("DvdReplace.AddFiles"), L.T("DvdReplace.AllFiles")) is { } paths)
            AdditionalFiles = AdditionalFiles.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [RelayCommand]
    private void ClearFiles() => AdditionalFiles = [];

    [RelayCommand]
    private void BrowseReader()
    {
        if (_shell.Dialogs?.PickOpen(L.T("DvdReplace.Reader"), L.T("DvdReplace.ExecutableFilter")) is string path)
            ReaderPath = path;
    }

    [RelayCommand]
    private async Task PackAsync()
    {
        if (!File.Exists(SourceIso.Trim()) || !(File.Exists(Payload.Trim()) || Directory.Exists(Payload.Trim()))
            || string.IsNullOrWhiteSpace(OutputIso))
        {
            _shell.ShowToast(L.T("操作未执行"), L.T("DvdReplace.PackInputs"), ToastKind.Info);
            return;
        }
        int fragmentBytes = 2048;
        if (UsesCustomGranularity && (!int.TryParse(FragmentSize, out fragmentBytes) || fragmentBytes is < 1 or > 2048))
        {
            _shell.ShowToast(L.T("操作未执行"), L.T("DvdReplace.FragmentRange"), ToastKind.Info);
            return;
        }

        ClearComparison();
        DvdDataReplacementRequest request = new(SourceIso.Trim(), Payload.Trim(), OutputIso.Trim(),
            (DvdDataPlacement)PlacementIndex, fragmentBytes,
            string.IsNullOrWhiteSpace(ReaderPath) ? null : ReaderPath.Trim(), AdditionalFiles,
            UsesCustomGranularity ? (byte)ReadProtectionIndex : (byte)0, UsesCustomGranularity && CrossSector);
        await _shell.RunImageJobAsync(L.T("DvdReplace.Packing"), request.OutputIso,
            (_, token) => DvdDataReplacement.Pack(request, cancellationToken: token));
    }

    [RelayCommand]
    private async Task ReadbackAsync()
    {
        string original = SourceIso.Trim(), output = OutputIso.Trim();
        if (!File.Exists(original) || !File.Exists(output))
        {
            _shell.ShowToast(L.T("操作未执行"), L.T("DvdReplace.CompareInputs"), ToastKind.Info);
            return;
        }

        string previewPath = TempFiles.GetCacheFilePath($"dvd-live-postprocess-{Guid.NewGuid():N}.png");
        BitmapSource? originalImage = null, resultImage = null, difference = null;
        if (await _shell.RunImageJobAsync(L.T("DvdReplace.Reading"), previewPath, (_, token) =>
            {
                try
                {
                    DvdDataReadback result = DvdDataReplacement.Readback(output, previewPath, original, token);
                    originalImage = LoadBitmap(result.BeforePath!);
                    resultImage = LoadBitmap(result.AfterPath);
                    difference = result.DifferencePath is string path ? LoadBitmap(path) : null;
                    return new DiscImageResult(previewPath);
                }
                finally
                {
                    string report = Path.ChangeExtension(previewPath, ".json");
                    JobDiagnostics.TryCleanup(() => File.Delete(report), _shell.AppendLog, report);
                }
            }))
        {
            BeforeImage = originalImage;
            AfterImage = resultImage;
            DifferenceImage = difference;
            ShowDifference = false;
        }
    }

    private static BitmapSource LoadBitmap(string path)
    {
        using FileStream stream = File.OpenRead(path);
        BitmapFrame frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return frame;
    }

    private void ClearComparison()
    {
        ShowDifference = false;
        BeforeImage = null;
        AfterImage = null;
        DifferenceImage = null;
    }
}
