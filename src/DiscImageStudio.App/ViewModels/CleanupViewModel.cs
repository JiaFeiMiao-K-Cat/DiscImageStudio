using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using MahApps.Metro.IconPacks;

namespace DiscImageStudio.ViewModels;

/// <summary>One cache category on the cleanup page.</summary>
public partial class CleanupItemViewModel : ObservableObject
{
    internal CleanupItemViewModel(CleanupKind kind, string title, string description, PackIconLucideKind icon,
        bool isRisky, bool selectedByDefault)
    {
        Kind = kind;
        Title = title;
        Description = description;
        Icon = icon;
        IsRisky = isRisky;
        SelectedByDefault = selectedByDefault;
    }

    internal CleanupKind Kind { get; }

    internal bool SelectedByDefault { get; }

    public string Title { get; }

    public string Description { get; }

    public PackIconLucideKind Icon { get; }

    /// <summary>Deleting it loses something the user may still want (an unfinished burn).</summary>
    public bool IsRisky { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContent))]
    private int _items;

    [ObservableProperty]
    private long _bytes;

    [ObservableProperty]
    private string _sizeText = "…";

    public bool HasContent => Items > 0;

    [RelayCommand]
    private void Toggle()
    {
        if (HasContent) IsSelected = !IsSelected;
    }
}

/// <summary>One recorded CD Extra burn package.</summary>
public partial class CleanupPackageViewModel : ObservableObject
{
    internal CleanupPackageViewModel(CleanupPackageInfo info)
    {
        Directory = info.Directory;
        Name = Path.GetFileName(info.Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Bytes = info.Bytes;
        string when = info.Modified == DateTime.MinValue
            ? string.Empty
            : info.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) + " · ";
        DetailText = when + L.F($"{info.Tracks} 首") + " · " + CleanupViewModel.FormatSize(info.Bytes);
    }

    public string Directory { get; }

    public string Name { get; }

    public string DetailText { get; }

    internal long Bytes { get; }

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Toggle() => IsSelected = !IsSelected;
}

/// <summary>The cleanup category of settings: measures the app's caches, logs, interrupted
/// burn data and recorded burn packages, and deletes what the user ticks after a
/// confirmation. It acts immediately, independent of Save/Cancel, like 清空缓存 always has.</summary>
public partial class CleanupViewModel : ObservableObject
{
    private int _generation;

    public CleanupViewModel()
    {
        Items =
        [
            new(CleanupKind.PreviewCache, L.T("预览缓存"),
                L.T("缩略图、合成图和预览图片。需要时会重新生成。"), PackIconLucideKind.Images, false, true),
            new(CleanupKind.MusicCache, L.T("音乐转换缓存"),
                L.T("MP3、FLAC 等音乐转换出的 CD 音频。需要时会重新转换。"), PackIconLucideKind.Disc3, false, true),
            new(CleanupKind.Logs, L.T("CD Extra 日志"),
                L.T("CD Extra 窗口每次任务的历史日志。"), PackIconLucideKind.ScrollText, false, true),
            new(CleanupKind.RecoveryPoints, L.T("刻录断点"),
                L.T("刻到一半中断时留下的图案数据。删除后这些盘无法再接着刻。"), PackIconLucideKind.History, true, false),
        ];
        foreach (CleanupItemViewModel item in Items) item.PropertyChanged += OnSelectionChanged;
        Packages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPackages));
    }

    public ObservableCollection<CleanupItemViewModel> Items { get; }

    public ObservableCollection<CleanupPackageViewModel> Packages { get; } = [];

    public bool HasPackages => Packages.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CleanCommand), nameof(RefreshAgainCommand), nameof(FindPackagesCommand))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CleanCommand), nameof(RefreshAgainCommand), nameof(FindPackagesCommand))]
    private bool _isCleaning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CleanCommand), nameof(FindPackagesCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _selectionText = string.Empty;

    [ObservableProperty]
    private string _message = string.Empty;

    /// <summary>Confirmation card, supplied by the page: title, message, confirm label.</summary>
    internal Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Folder picker, supplied by the page: dialog title plus a starting folder.</summary>
    internal Func<string, string?, string?>? PickDirectory { get; set; }

    private long SelectedBytes => Items.Where(item => item.IsSelected).Sum(item => item.Bytes)
        + Packages.Where(package => package.IsSelected).Sum(package => package.Bytes);

    private bool AnySelected => Items.Any(item => item.IsSelected && item.HasContent)
        || Packages.Any(package => package.IsSelected);

    /// <summary>Measures everything on a worker thread; called when the category opens.</summary>
    public async Task RefreshAsync()
    {
        if (IsScanning || IsCleaning) return;
        int generation = ++_generation;
        IsScanning = true;
        try
        {
            Snapshot snapshot = await Task.Run(Measure);
            if (generation == _generation) Apply(snapshot);
        }
        finally
        {
            IsScanning = false;
        }
    }

    /// <summary>Synchronous refresh for off-screen snapshots.</summary>
    internal void RefreshNow() => Apply(Measure());

    private sealed record Snapshot(IReadOnlyDictionary<CleanupKind, CleanupUsage> Usage,
        IReadOnlyList<CleanupPackageInfo> Packages);

    private static Snapshot Measure()
    {
        Dictionary<CleanupKind, CleanupUsage> usage = [];
        foreach (CleanupKind kind in Enum.GetValues<CleanupKind>())
        {
            try { usage[kind] = StorageCleanup.Measure(kind); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { usage[kind] = default; }
        }
        return new(usage, StorageCleanup.ListPackages());
    }

    private void Apply(Snapshot snapshot)
    {
        foreach (CleanupItemViewModel item in Items)
        {
            CleanupUsage usage = snapshot.Usage.GetValueOrDefault(item.Kind);
            bool wasEmpty = !item.HasContent;
            item.Items = usage.Items;
            item.Bytes = usage.Bytes;
            item.SizeText = usage.Items == 0 ? L.T("没有内容") : FormatSize(usage.Bytes);
            if (!item.HasContent) item.IsSelected = false;
            else if (wasEmpty) item.IsSelected = item.SelectedByDefault;
        }

        HashSet<string> ticked = new(Packages.Where(package => package.IsSelected).Select(package => package.Directory),
            StringComparer.OrdinalIgnoreCase);
        foreach (CleanupPackageViewModel package in Packages) package.PropertyChanged -= OnSelectionChanged;
        Packages.Clear();
        foreach (CleanupPackageInfo info in snapshot.Packages)
        {
            CleanupPackageViewModel package = new(info) { IsSelected = ticked.Contains(info.Directory) };
            package.PropertyChanged += OnSelectionChanged;
            Packages.Add(package);
        }
        UpdateSelection();
    }

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CleanupItemViewModel.IsSelected) or nameof(CleanupItemViewModel.Bytes))
            UpdateSelection();
    }

    private void UpdateSelection()
    {
        SelectionText = AnySelected
            ? L.F($"已选 {FormatSize(SelectedBytes)}")
            : L.T("未选择要清理的内容");
        CleanCommand.NotifyCanExecuteChanged();
        SelectAllPackagesCommand.NotifyCanExecuteChanged();
    }

    private bool CanClean() => !IsBusy && !IsScanning && !IsCleaning && AnySelected;

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        CleanupItemViewModel[] items = Items.Where(item => item.IsSelected && item.HasContent).ToArray();
        string[] packages = Packages.Where(package => package.IsSelected).Select(package => package.Directory).ToArray();
        List<string> lines = items.Select(item => "· " + item.Title + "（" + item.SizeText + "）").ToList();
        if (packages.Length > 0)
        {
            lines.Add("· " + L.F($"{packages.Length} 个 CD Extra 刻录包（{FormatSize(Packages.Where(package => package.IsSelected).Sum(package => package.Bytes))}）"));
        }
        string message = L.T("将永久删除：") + "\n" + string.Join("\n", lines);
        if (items.Any(item => item.IsRisky) || packages.Length > 0)
        {
            message += "\n\n" + L.T("删除刻录包或刻录断点后，无法再用它们刻录或接着刻录。");
        }
        if (Confirm is not null && !await Confirm(L.T("清理所选内容"), message, L.T("清理")))
        {
            return;
        }

        IsCleaning = true;
        Message = L.T("正在清理…");
        try
        {
            (long freed, int skipped) = await Task.Run(() =>
            {
                long bytes = 0;
                int missed = 0;
                foreach (CleanupItemViewModel item in items)
                {
                    CleanupUsage removed = StorageCleanup.Clean(item.Kind);
                    bytes += removed.Bytes;
                    missed += Math.Max(0, item.Items - removed.Items);
                }
                foreach (string package in packages)
                {
                    long? removed = StorageCleanup.DeletePackage(package);
                    if (removed is { } value) bytes += value;
                    else missed++;
                }
                return (bytes, missed);
            });
            Message = skipped == 0
                ? L.F($"已释放 {FormatSize(freed)}。")
                : L.F($"已释放 {FormatSize(freed)}。有 {skipped} 项正在使用或无法删除，已跳过。");
        }
        finally
        {
            IsCleaning = false;
        }
        await RefreshAsync();
    }

    private bool CanRefresh() => !IsScanning && !IsCleaning;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAgainAsync()
    {
        Message = string.Empty;
        return RefreshAsync();
    }

    private bool CanSelectAllPackages() => Packages.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSelectAllPackages))]
    private void SelectAllPackages()
    {
        bool select = Packages.Any(package => !package.IsSelected);
        foreach (CleanupPackageViewModel package in Packages) package.IsSelected = select;
    }

    private bool CanFindPackages() => !IsBusy && !IsScanning && !IsCleaning;

    [RelayCommand(CanExecute = nameof(CanFindPackages))]
    private async Task FindPackagesAsync()
    {
        string? folder = PickDirectory?.Invoke(L.T("选择刻录包所在的文件夹"), null);
        if (folder is null) return;
        int found = await Task.Run(() => CdExtraPackageIndex.AddFrom(folder));
        Message = found == 0
            ? L.T("这个文件夹里没有找到刻录包。")
            : L.F($"找到 {found} 个刻录包。");
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenPackage(CleanupPackageViewModel? package)
    {
        if (package is null) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = package.Directory, UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Message = L.T("无法打开文件夹：") + exception.Message;
        }
    }

    internal static string FormatSize(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} {units[unit]}"
            : value.ToString("0.#", CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
