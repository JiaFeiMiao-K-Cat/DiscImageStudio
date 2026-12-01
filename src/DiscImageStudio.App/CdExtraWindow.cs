using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Controls;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using MahApps.Metro.IconPacks;
using Microsoft.Win32;

namespace DiscImageStudio;

/// <summary>A separate audio-first workflow. Opening or using it does not change
/// the project's ordinary data-disc placement or its calibrated preset.</summary>
public sealed partial class CdExtraWindow : TransitionWindow
{
    private string? _artwork;

    /// <summary>Renders the project's full-size picture when a package is first prepared. The
    /// 8192 px composite takes seconds, so the window opens without it; the design page cannot
    /// change while this modal window is open, so the later render gives the same picture.</summary>
    public Func<Task<string>>? ArtworkSource
    {
        get => _artworkSource;
        init
        {
            _artworkSource = value;
            if (value is not null) _summary.Text = Zh.T("使用当前工程的图案与影调。", "Uses the current project's picture and tone.");
        }
    }
    private readonly Func<Task<string>>? _artworkSource;
    private readonly CdDiscParameters _geometry;
    private readonly ToneProfile _tone;
    private readonly ObservableCollection<string> _music = [];
    // The list shows one row per file with the silence in front of it; gaps are kept per file
    // so they follow a track that is moved, and survive removing and re-adding the rows.
    private readonly ObservableCollection<ViewModels.CdExtraMusicRow> _rows = [];
    private readonly Dictionary<string, long> _gapBefore = new(StringComparer.OrdinalIgnoreCase);
    private bool _rebuildingRows;
    private CdExtraPackage? _package;
    private readonly ViewModels.CdExtraCdTextModel _text;
    private bool _switchingSource;
    private string? _directory;
    private readonly ViewModels.BurnMilestonesViewModel _milestones = new();
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _speedQuery;
    private bool _refreshingDevices;
    private bool _refreshMediaAfterTask;
    private bool _closed;
    private StreamWriter? _historyLog;
    internal static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscImageStudio", "CDExtra", "Logs");

    public CdExtraWindow(string? artwork, CdDiscParameters geometry, ToneProfile tone,
        ProjectCdText? projectCdText = null, IReadOnlyDictionary<string, CdTextTrack>? projectTrackTexts = null)
    {
        _artwork = artwork;
        _geometry = geometry;
        _tone = tone;
        // The window keeps its own CD-TEXT, off until ticked here: it starts from this window's
        // music tags, or from the design page when that is chosen, and never writes back.
        _text = new ViewModels.CdExtraCdTextModel(projectCdText, projectTrackTexts);
        InitializeComponent();
        CdTextFields.DataContext = _text;
        _text.SyncTracks(_music);
        _text.Changed += () =>
        {
            if (_package is not null && CdTextCheck.IsChecked == true) InvalidatePackage(Zh.T("CD-TEXT 已修改，请重新准备刻录包。", "CD-TEXT has changed; prepare the package again."));
        };
        SourceDesignChoice.IsEnabled = _text.HasDesignText;
        if (!_text.HasDesignText) SourceDesignChoice.ToolTip = Zh.T("设计页没有填写 CD-TEXT。", "The design page has no CD-TEXT.");
        SourceWindowChoice.Checked += (_, _) => SwitchSource(ViewModels.CdExtraTextSource.Window);
        SourceDesignChoice.Checked += (_, _) => SwitchSource(ViewModels.CdExtraTextSource.Design);
        LookupButton.Click += (_, _) => LookUpAlbum();
        CdTextCheck.Checked += (_, _) => InvalidatePackage();
        CdTextCheck.Unchecked += (_, _) => InvalidatePackage();
        MilestoneStrip.DataContext = _milestones;
        MilestoneGate.SetBinding(VisibilityGate.IsOpenProperty,
            new System.Windows.Data.Binding(nameof(ViewModels.BurnMilestonesViewModel.IsVisible)) { Source = _milestones });

        _list.ItemsSource = _rows;
        _summary.Text = artwork is null
            ? Zh.T("可打开已有刻录包。准备新包前，请在设计页导入图案。", "You can open an existing package. To prepare a new one, import a picture on the design page first.")
            : Zh.T("使用当前工程的图案与影调。", "Uses the current project's picture and tone.");
        AddMusicButton.Click += (_, _) => AddMusic();
        SortMusicButton.Click += (_, _) => SortMusicByFileName();
        _music.CollectionChanged += (_, _) =>
        {
            SortMusicButton.IsEnabled = _music.Count > 1;
            _text.SyncTracks(_music);
            RebuildRows();
        };
        NoGapsButton.Click += (_, _) => SetAllGaps("0");
        DefaultGapsButton.Click += (_, _) => SetAllGaps("2");
        MoveUpButton.Click += (_, _) => Move(-1);
        MoveDownButton.Click += (_, _) => Move(1);
        RemoveMusicButton.Click += (_, _) =>
        {
            if (_list.SelectedIndex < 0) return;
            _music.RemoveAt(_list.SelectedIndex);
            InvalidatePackage();
        };
        PreparePackageButton.Click += async (_, _) => await PrepareAsync();
        OpenPackageButton.Click += async (_, _) => await LoadAsync();
        RefreshDevicesButton.Click += async (_, _) => await RefreshDevicesAsync();
        _devices.SelectionChanged += async (_, _) => await RefreshWriteSpeedsAsync();
        _speed.SelectionChanged += (_, _) => UpdateMediaActions();
        ResumePictureButton.Click += async (_, _) => await ResumePictureAsync();
        CheckMediaButton.Click += async (_, _) => await CheckMediaAsync();
        _burn.Click += async (_, _) => await BurnAsync();
        _cancel.Click += (_, _) =>
        {
            _operation?.Cancel();
            _cancel.IsEnabled = false;
            Append(Zh.T("已请求取消，等待当前设备操作返回。", "Cancellation requested; waiting for the current device operation to return."));
        };
        HistoryButton.Click += (_, _) => OpenHistory();
        Loaded += async (_, _) => await RefreshDevicesAsync();
        Closing += OnClosing;
        PreviewKeyDown += (_, e) => { if (CdTextConfirm.HandleKeyDown(e.Key, System.Windows.Input.Keyboard.Modifiers)) e.Handled = true; };
        Closed += (_, _) => CdTextConfirm.CancelPending();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowCorners.Apply(this);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        WindowCorners.EnableTransitions(handle);
        HwndSource.FromHwnd(handle)?.AddHook(OnWindowMessage);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _speedQuery?.Cancel();
        base.OnClosed(e);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmDeviceChange = 0x0219;
        const int DeviceArrival = 0x8000;
        const int DeviceRemoval = 0x8004;
        const int VolumeDevice = 2;
        const int MediaFlag = 1;
        // DEV_BROADCAST_VOLUME: three DWORD header fields, the drive mask, then the flags.
        if (message == WmDeviceChange && wParam.ToInt64() is DeviceArrival or DeviceRemoval
            && lParam != IntPtr.Zero && Marshal.ReadInt32(lParam) >= 18
            && Marshal.ReadInt32(lParam, 4) == VolumeDevice && (Marshal.ReadInt16(lParam, 16) & MediaFlag) != 0)
        {
            int driveMask = Marshal.ReadInt32(lParam, 12);
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (_devices.SelectedItem is OpticalBurnDevice device
                    && (device.VolumePaths.Count == 0 || device.VolumePaths.Any(path =>
                        path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0])
                        && (driveMask & (1 << (char.ToUpperInvariant(path[0]) - 'A'))) != 0)))
                {
                    await RefreshWriteSpeedsAsync();
                }
            });
        }
        return IntPtr.Zero;
    }

    private void AddMusic()
    {
        OpenFileDialog dialog = new() { Multiselect = true, CheckFileExists = true,
            Filter = Zh.T("音乐文件|*.wav;*.mp3;*.flac;*.m4a;*.aac;*.wma|所有文件|*.*", "Music files|*.wav;*.mp3;*.flac;*.m4a;*.aac;*.wma|All files|*.*"), Title = Zh.T("添加音乐（按列表顺序刻录）", "Add music (burned in list order)") };
        if (dialog.ShowDialog(this) != true) return;
        foreach (string path in dialog.FileNames) _music.Add(path);
        InvalidatePackage();
    }
    private void SortMusicByFileName()
    {
        var comparer = StringComparer.Create(CultureInfo.CurrentCulture,
            CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        var sorted = _music.Select((path, index) => (Path: path, Index: index))
            .OrderBy(track => Path.GetFileName(track.Path), comparer)
            .ToArray();
        if (sorted.Select(track => track.Index).SequenceEqual(Enumerable.Range(0, sorted.Length))) return;

        int originalSelection = _list.SelectedIndex;
        _music.Clear();
        foreach (var track in sorted) _music.Add(track.Path);
        _list.SelectedIndex = Array.FindIndex(sorted, track => track.Index == originalSelection);
        InvalidatePackage();
    }

    private void Move(int delta)
    {
        int from = _list.SelectedIndex, to = from + delta;
        if (from < 0 || to < 0 || to >= _music.Count) return;
        _music.Move(from, to); _list.SelectedIndex = to; InvalidatePackage();
    }
    private void RebuildRows()
    {
        _rebuildingRows = true;
        try
        {
            _rows.Clear();
            for (int index = 0; index < _music.Count; index++)
            {
                string path = _music[index];
                _rows.Add(new ViewModels.CdExtraMusicRow(path, index + 1,
                    _gapBefore.TryGetValue(path, out long gap) ? gap : null, OnGapChanged));
            }
        }
        finally
        {
            _rebuildingRows = false;
        }
        bool several = _music.Count > 1;
        NoGapsButton.IsEnabled = several;
        DefaultGapsButton.IsEnabled = several;
    }

    private void OnGapChanged(ViewModels.CdExtraMusicRow row)
    {
        if (_rebuildingRows) return;
        if (!row.GapInvalid) _gapBefore[row.Path] = row.GapSectors;
        if (_package is not null) InvalidatePackage(Zh.T("曲间停顿已修改，请重新准备刻录包。", "The track gaps have changed; prepare the package again."));
    }

    private void SetAllGaps(string seconds)
    {
        foreach (ViewModels.CdExtraMusicRow row in _rows.Where(row => row.HasGap)) row.GapText = seconds;
    }

    /// <summary>The silence before each track after the first, in blocks; null when they are
    /// all the default. Throws when a field does not hold 0–60 seconds.</summary>
    private long[]? CollectGaps()
    {
        if (_rows.Skip(1).FirstOrDefault(row => row.GapInvalid) is { } bad)
            throw new ArgumentException(Zh.F($"第 {bad.Number} 首前的停顿要填 0 到 60 秒之间的数字。", $"The gap before track {bad.Number} must be a number from 0 to 60 seconds."));
        long[] gaps = _rows.Skip(1).Select(row => row.GapSectors).ToArray();
        return CdExtraLayout.IsDefaultGaps(gaps) ? null : gaps;
    }

    private void InvalidatePackage(string? reason = null)
    {
        reason ??= Zh.T("音乐列表已变化，请重新准备刻录包。", "The music list has changed; prepare the package again.");
        _package = null; _directory = null; _burn.IsEnabled = false;
        _summary.Text = reason;
        PackageRangeDisc.Visibility = Visibility.Collapsed;
    }

    private async Task RefreshDevicesAsync()
    {
        if (_refreshingDevices || _operation is not null) return;
        _refreshingDevices = true;
        RefreshDevicesButton.IsEnabled = false;
        _devices.IsEnabled = false;
        _speedQuery?.Cancel();
        _speed.ItemsSource = null;
        _speedHint.Text = Zh.T("正在读取刻录机…", "Looking for recorders…");
        UpdateMediaActions();
        try
        {
            string? selectedId = (_devices.SelectedItem as OpticalBurnDevice)?.Id;
            var devices = await new WindowsImapiBurner().GetDevicesAsync();
            if (_closed) return;
            _devices.ItemsSource = devices;
            _devices.SelectedItem = devices.FirstOrDefault(device => device.Id == selectedId) ?? devices.FirstOrDefault();
            if (devices.Count == 0) Append(Zh.T("没有检测到刻录机。仍可准备刻录包。", "No recorder found. You can still prepare a package."));
        }
        catch (Exception e) { Append(Zh.T("检测刻录机失败：", "Could not look for recorders: ") + e.Message); }
        finally
        {
            _refreshingDevices = false;
            RefreshDevicesButton.IsEnabled = true;
            _devices.IsEnabled = true;
        }
        await RefreshWriteSpeedsAsync();
    }

    private async Task RefreshWriteSpeedsAsync()
    {
        if (_closed || _refreshingDevices) return;
        if (_operation is not null)
        {
            _refreshMediaAfterTask = true;
            return;
        }

        _speedQuery?.Cancel();
        _speed.ItemsSource = null;
        _speedHint.ToolTip = null;
        UpdateMediaActions();
        if (_devices.SelectedItem is not OpticalBurnDevice device)
        {
            _speedHint.Text = Zh.T("请选择刻录机。", "Select a recorder.");
            return;
        }

        using CancellationTokenSource query = new();
        _speedQuery = query;
        _speedHint.Text = Zh.T("正在读取当前盘片的可用倍速…", "Reading the speeds available for this disc…");
        try
        {
            var speeds = await new WindowsImapiBurner().GetSupportedWriteSpeedsAsync(device.Id, OpticalBurnMediaKind.CdAudio, query.Token);
            if (query.IsCancellationRequested) return;
            _speed.ItemsSource = speeds.Select(speed => new WriteSpeedChoice(speed)).ToArray();
            _speed.SelectedIndex = speeds.Count == 0 ? -1 : 0;
            _speedHint.Text = speeds.Count == 0
                ? Zh.T("刻录机未报告可用倍速。请确认空白 CD-R 已就绪，然后刷新。", "The recorder reported no speeds. Make sure a blank CD-R is ready, then refresh.")
                : string.Empty;
            UpdateMediaActions();
        }
        catch (OperationCanceledException) when (query.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (query.IsCancellationRequested) return;
            _speedHint.Text = e is InvalidOperationException ? e.Message : Zh.T("无法读取倍速。请确认空白 CD-R 已就绪，然后刷新。", "Could not read the speeds. Make sure a blank CD-R is ready, then refresh.");
            _speedHint.ToolTip = e.Message;
        }
        finally
        {
            if (_speedQuery == query) _speedQuery = null;
        }
    }

    private void UpdateMediaActions()
    {
        bool speedSelected = _speed.SelectedItem is WriteSpeedChoice;
        bool idle = _operation is null && !_refreshingDevices;
        _speed.IsEnabled = idle && _speed.HasItems;
        ResumePictureButton.IsEnabled = idle && _devices.SelectedItem is OpticalBurnDevice;
        CheckMediaButton.IsEnabled = idle && speedSelected;
        _burn.IsEnabled = idle && speedSelected && _package is not null;
    }

    private sealed record WriteSpeedChoice(OpticalWriteSpeed Speed)
    {
        public string DisplayName => $"{Speed.GetMultiplier(OpticalBurnMediaKind.CdAudio):0.##}×"
            + (Speed.RotationTypeIsPureCav ? " (CAV)" : string.Empty);
    }
    private async Task PrepareAsync()
    {
        if (_artwork is null && _artworkSource is null) { Append(Zh.T("请先在设计页导入图案。", "Import a picture on the design page first.")); return; }
        if (CdTextCheck.IsChecked == true && !await ConfirmCdTextIssuesAsync()) return;
        OpenFolderDialog dialog = new() { Title = Zh.T("选择刻录包的保存目录（将在其中新建子目录）", "Choose where to save the package (a subfolder is created there)") };
        if (dialog.ShowDialog(this) != true) return;
        string[] music = _music.ToArray();
        long[]? gaps;
        try { gaps = CollectGaps(); }
        catch (ArgumentException e) { Append(e.Message); return; }
        CdExtraPackageCdText? cdText = CdTextCheck.IsChecked == true ? CollectCdText(music) : null;
        if (cdText is not null)
        {
            try { _ = CdTextPacks.Encode(cdText.ToAlbum()); }
            catch (CdTextTooLongException e) { Append(Zh.F($"CD-TEXT 文字太长：需要 {e.Packs} 个数据包，一张盘最多 {CdTextPacks.MaximumTextPacks} 个。", $"The CD-TEXT is too long: it needs {e.Packs} packs and a disc holds at most {CdTextPacks.MaximumTextPacks}.")); return; }
        }
        string destination = Path.Combine(dialog.FolderName, "CDExtra-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
        await RunAsync(Zh.T("准备刻录包", "Prepare package"), async (token, status) =>
        {
            IProgress<string> progress = new Progress<string>(Append);
            if (_artwork is null)
            {
                Append(Zh.T("正在生成当前工程的图案…", "Rendering the current project's picture…"));
                _artwork = await _artworkSource!();
            }
            string artwork = _artwork;
            var package = await StaWorker.RunAsync(() => CdExtraPackage.Create(destination, artwork, music,
                _geometry, _tone, progress.Report, token, status, cdText, gaps));
            SetPackage(destination, package);
            Append(Zh.T("刻录包准备完成：", "Package ready: ") + destination);
        });
    }
    /// <summary>The window's own CD-TEXT table, one entry per track in list order.</summary>
    private CdExtraPackageCdText CollectCdText(IReadOnlyList<string> music)
    {
        _text.SyncTracks(music);
        return _text.Collect();
    }

    /// <summary>Switches where the CD-TEXT starts from, asking before replacing edited text.</summary>
    private async void SwitchSource(ViewModels.CdExtraTextSource source)
    {
        if (_switchingSource || _text.Source == source) return;
        string name = source == ViewModels.CdExtraTextSource.Design ? Zh.T("“设计”页的信息", "the design page's information") : Zh.T("本窗口导入音源的标签", "the tags of the music added in this window");
        if (_text.IsEdited && !await CdTextConfirm.ShowAsync(Zh.T("更换 CD-TEXT 来源", "Change the CD-TEXT source"),
                Zh.F($"改用{name}会替换专辑名、专辑艺术家和每首曲目的文字，包括已修改、查找或翻译的内容。", $"Switching to {name} replaces the album title, the album artist and every track's text, including anything you edited, looked up or translated."), Zh.T("替换", "Replace")))
        {
            _switchingSource = true;
            (_text.Source == ViewModels.CdExtraTextSource.Design ? SourceDesignChoice : SourceWindowChoice).IsChecked = true;
            _switchingSource = false;
            return;
        }
        _text.FillFrom(source);
    }

    /// <summary>Before a package is made, lists every field that most players will not show
    /// correctly; the user may still go on.</summary>
    private async Task<bool> ConfirmCdTextIssuesAsync()
    {
        _text.SyncTracks(_music);
        IReadOnlyList<string> lines = _text.IssueLines();
        if (lines.Count == 0) return true;
        string list = string.Join("\n", lines.Take(8)) + (lines.Count > 8 ? Zh.F($"\n……共 {lines.Count} 项", $"\n… {lines.Count} items in total") : string.Empty);
        return await CdTextConfirm.ShowPrimaryAsync(Zh.T("检查 CD-TEXT", "Check the CD-TEXT"),
            Zh.F($"以下文字不是纯拉丁字母，整张盘的 CD-TEXT 将用日文 MS-JIS 编码，Windows 媒体播放器、VLC 等可能显示乱码：\n\n{list}\n\n可先用“在线查找专辑信息”换成官方英文或罗马字名称，或直接修改标出的字段。", $"The text below is not plain Latin, so the whole disc's CD-TEXT will be encoded as Japanese MS-JIS, which Windows Media Player, VLC and others may show as garbage:\n\n{list}\n\nYou can use \"Look up album info online\" to get the official English or romanized names, or edit the marked fields."),
            Zh.T("仍然准备", "Prepare anyway"), MahApps.Metro.IconPacks.PackIconLucideKind.TriangleAlert);
    }

    private void ShowNotice(string? text)
    {
        CdTextNotice.Text = text ?? string.Empty;
        CdTextNotice.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LookUpAlbum()
    {
        ShowNotice(null);
        if (_text.Rows.Count == 0) { Append(Zh.T("请先添加音乐，再查找专辑信息。", "Add music before looking up album info.")); return; }
        if (new AlbumLookupWindow(_text) { Owner = this }.ShowDialog() == true)
            Append(Zh.T("已填入在线查到的专辑信息（仅本窗口）。", "The album info found online has been filled in (this window only)."));
    }

    private async Task LoadAsync()
    {
        OpenFileDialog dialog = new() { Filter = Zh.T("CD Extra 刻录包|package.cdextra.json", "CD Extra package|package.cdextra.json"), Title = Zh.T("打开刻录包", "Open package") };
        if (dialog.ShowDialog(this) != true) return;
        string directory = Path.GetDirectoryName(dialog.FileName)!;
        await RunAsync(Zh.T("打开刻录包", "Open package"), async (token, _) =>
        {
            var package = await Task.Run(() => { token.ThrowIfCancellationRequested(); return CdExtraPackage.Load(directory); }, token);
            for (int i = 1; i < package.Tracks.Count; i++)
                _gapBefore[Path.Combine(directory, package.Tracks[i].File)] = package.Tracks[i].GapBefore ?? CdExtraLayout.DefaultTrackGapSectors;
            _music.Clear(); foreach (var t in package.Tracks) _music.Add(Path.Combine(directory, t.File));
            CdTextCheck.IsChecked = package.CdText is not null;
            _text.LoadPackage(package.CdText);
            SetPackage(directory, package);
            Append(Zh.T("已打开刻录包：", "Package opened: ") + directory);
        });
    }
    private void SetPackage(string directory, CdExtraPackage package)
    {
        _package = package; _directory = directory;
        // Listed on the settings cleanup page; the user picks the folder, so nothing else records it.
        CdExtraPackageIndex.Remember(directory);
        ShowRanges(package, directory);
        double minutes = package.Tracks.Sum(t => t.Sectors) / 75.0 / 60;
        double radius = package.Geometry.RadiusFromByte(package.EstimatedStart * 2352);
        _summary.Text = Zh.F($"已准备 {package.Tracks.Count} 首 · 音乐 {minutes:F2} 分钟", $"{package.Tracks.Count} tracks ready · {minutes:F2} min of music")
            + (package.CdText is { } text ? $" · CD-TEXT：{text.AlbumTitle ?? text.Tracks[0].Title}" : string.Empty) + "\n"
            + Zh.F($"估计绘图起始半径约 {radius:F2} mm（刻录时按实际会话起点重算）。\n刻录包：{directory}", $"The picture is estimated to start at a radius of about {radius:F2} mm (recalculated from the real session start when burning).\nPackage: {directory}");
    }
    /// <summary>Track rings from the package's plan (predicted session 2 start; the burn
    /// measures the real one). Clicking a ring selects the track in the list and back.</summary>
    private void ShowRanges(CdExtraPackage package, string directory)
    {
        CdExtraLayout layout = CdExtraLayout.Plan(package.Geometry, package.Tracks.Select(t => t.Sectors).ToArray(),
            trackGaps: package.TrackGaps);
        PackageRangeDisc.Tracks = Controls.CdTrackRange.FromLayout(layout, index =>
        {
            CdTextTrack? text = package.CdText is { } cd && index < cd.Tracks.Count ? cd.Tracks[index] : null;
            return (text?.Title ?? Path.GetFileNameWithoutExtension(package.Tracks[index].Title), text?.Performer, null);
        });
        PackageRangeDisc.Session2InnerRadiusMm = layout.PictureInnerRadiusMm;
        PackageRangeDisc.Session2OuterRadiusMm = layout.PictureOuterRadiusMm;
        PackageRangeDisc.ModeText = package.CdText is null && package.TrackGaps is not null
            ? Zh.T("按 SAO（自定义曲间停顿）", "SAO (custom track gaps)")
            : ViewModels.CdMusicViewModel.DescribeWriteMode(package.CdText is not null);
        PackageRangeDisc.Visibility = Visibility.Visible;
        if (!_rangeLinked)
        {
            _rangeLinked = true;
            PackageRangeDisc.SetBinding(Controls.CdTrackRangeDisc.SelectedIndexProperty,
                new System.Windows.Data.Binding(nameof(ListBox.SelectedIndex)) { Source = _list, Mode = System.Windows.Data.BindingMode.TwoWay });
        }
    }

    private bool _rangeLinked;

    private async Task BurnAsync()
    {
        if (_package is null || _directory is null) return;
        if (_devices.SelectedItem is not OpticalBurnDevice device) { Append(Zh.T("请选择刻录机。", "Select a recorder.")); return; }
        if (_speed.SelectedItem is not WriteSpeedChoice choice) return;
        if (!await CdTextConfirm.ShowAsync(Zh.T("确认 CD Extra 刻录", "Confirm the CD Extra burn"),
            Zh.F($"即将写入 {device.DisplayName}：\n{_package.Tracks.Count} 首音乐＋外圈图案数据，最后封盘。\n\n", $"About to write to {device.DisplayName}:\n{_package.Tracks.Count} music tracks plus the picture data on the outer rings, then the disc is closed.\n\n")
            + Zh.T("需要空白 CD-R。开始后取消或断电可能使盘片报废。是否开始？", "A blank CD-R is needed. Cancelling or losing power after the start may ruin the disc. Start?"), Zh.T("开始刻录", "Start burning"))) return;
        string directory = _directory;
        bool eject = EjectCheck.IsChecked == true;
        bool verifyPicture = VerifyPictureCheck.IsChecked == true;
        await RunAsync(Zh.T("刻录 CD Extra", "Burn CD Extra"), async (token, status) =>
        {
            _refreshMediaAfterTask = true;
            Append(Zh.F($"刻录机：{device.DisplayName}，请求 {choice.DisplayName}。刻录包：{directory}", $"Recorder: {device.DisplayName}, requested speed {choice.DisplayName}. Package: {directory}"));
            CdExtraPackage package = await Task.Run(() => CdExtraPackage.Load(directory), token);
            IProgress<string> progress = new Progress<string>(Append);
            var request = await StaWorker.RunAsync(() => package.CreateBurnRequest(
                directory, device.Id, choice.Speed, token, progress.Report));
            request = request with { EjectOnSuccess = eject };
            if (request.CdText is not null)
            {
                request = request with
                {
                    // Asked from the burn thread, which waits for the app's own card on the UI thread.
                    ConfirmWithoutCdText = reason => Dispatcher.InvokeAsync(() => CdTextConfirm.ShowAsync(Zh.T("光驱无法写入 CD-TEXT", "The drive cannot write CD-TEXT"),
                        reason + Zh.T("\n\n继续刻录时盘片不会带有专辑、曲名和艺术家文字，音乐与图案照常写入；盘片目前仍未写入任何数据。是否不带 CD-TEXT 继续？", "\n\nIf you continue, the disc will carry no album, title or artist text; the music and the picture are written as usual. Nothing has been written to the disc yet. Continue without CD-TEXT?"),
                        Zh.T("不带 CD-TEXT 继续", "Continue without CD-TEXT"))).Task.Unwrap().GetAwaiter().GetResult(),
                };
            }
            if (request.HasCustomTrackGaps)
            {
                request = request with
                {
                    ConfirmDefaultTrackGaps = reason => Dispatcher.InvokeAsync(() => CdTextConfirm.ShowAsync(Zh.T("光驱无法按所选停顿写入", "The drive cannot write the chosen gaps"),
                        reason + Zh.T("\n\n继续刻录时每两首之间会是约 2 秒的停顿，音乐与图案照常写入；盘片目前仍未写入任何数据。是否改用 2 秒停顿继续？", "\n\nIf you continue, there will be a gap of about 2 seconds between tracks; the music and the picture are written as usual. Nothing has been written to the disc yet. Continue with 2-second gaps?"),
                        Zh.T("改用 2 秒继续", "Continue with 2 s"))).Task.Unwrap().GetAwaiter().GetResult(),
                };
            }
            request = request with { VerifyPicture = verifyPicture };
            string? lastPhase = null;
            _milestones.Begin(testWrite: request.TestWrite, cdText: request.CdText is not null);
            var deviceProgress = new Progress<OpticalBurnProgress>(value =>
            {
                if (_operation?.Token != token) return;
                _milestones.Observe(value);
                if (value.Stage is "diagnostic" or "reconnect" || lastPhase != value.Stage) Append(value.Message);
                lastPhase = value.Stage;
                status.Report(new(value.Message, value.TotalBytes > 0 ? value.Fraction : null));
            });
            CdExtraBurnResult result;
            try
            {
                result = await new WindowsImapiBurner().BurnCdExtraAsync(request, deviceProgress, token);
            }
            catch (Exception e)
            {
                _milestones.Fail(e.Message, cancelled: e is OperationCanceledException);
                throw;
            }

            if (result.VerifiedPictureSectors > 0)
            {
                _milestones.Succeed(L.F($"图案轨 {result.VerifiedPictureSectors:N0} 个扇区读回一致"));
                Append(Zh.F($"已封盘，图案轨 {result.VerifiedPictureSectors:N0} 个扇区全部读回校验通过。", $"Disc closed; all {result.VerifiedPictureSectors:N0} sectors of the picture track were read back and verified."));
            }
            else
            {
                _milestones.Succeed();
                Append(Zh.T("已封盘；本次没有读回校验图案。", "Disc closed; the picture was not read back this time."));
            }
            if (package.CdText is { } expected)
                Append(ViewModels.CdTextReadback.Report(_milestones, expected.ToAlbum(), result.CdText));
        });
    }

    private async Task ResumePictureAsync()
    {
        if (_operation is not null || _devices.SelectedItem is not OpticalBurnDevice device) return;
        string? path = new FileDialogService(() => this).PickCdExtraCheckpoint(_directory);
        if (path is null || !await CdTextConfirm.ShowPrimaryAsync(Zh.T("图案断点续写与校验", "Resume / verify the picture"),
            Zh.F($"{device.DisplayName}\n{path}\n\n确认原盘与已写数据后续写缺失部分。已封盘时只读校验。", $"{device.DisplayName}\n{path}\n\nThe original disc and the data already written are checked before the missing part is written. A closed disc is only verified."), Zh.T("开始", "Start"),
            PackIconLucideKind.Disc3)) return;
        await RunAsync(Zh.T("图案断点续写与校验", "Resume / verify the picture"), async (token, status) =>
        {
            _refreshMediaAfterTask = true;
            _milestones.Begin(resume: true);
            var progress = new Progress<OpticalBurnProgress>(p =>
            {
                if (_operation?.Token != token) return;
                _milestones.Observe(p);
                if (p.Stage is "diagnostic" or "reconnect" or "finalize" or "complete") Append(p.Message);
                status.Report(new(p.Message, p.TotalBytes > 0 ? p.Fraction : null));
            });
            long sectors;
            try
            {
                sectors = await new WindowsImapiBurner().ResumeCdExtraPictureAsync(device.Id, path, progress, token);
            }
            catch (Exception e)
            {
                _milestones.Fail(e.Message, cancelled: e is OperationCanceledException);
                throw;
            }

            _milestones.Succeed(L.F($"图案轨全部 {sectors:N0} 个扇区读回一致"));
            Append(Zh.F($"图案轨 {sectors:N0} 个扇区全部读回校验通过。", $"All {sectors:N0} sectors of the picture track were read back and verified."));
        });
    }

    private async Task CheckMediaAsync()
    {
        if (_devices.SelectedItem is not OpticalBurnDevice device) { Append(Zh.T("请选择刻录机。", "Select a recorder.")); return; }
        if (_speed.SelectedItem is not WriteSpeedChoice choice) return;
        await RunAsync(Zh.T("检查空白盘", "Check the blank disc"), async (token, _) =>
        {
            Append(Zh.F($"刻录机：{device.DisplayName}，请求 {choice.DisplayName}。", $"Recorder: {device.DisplayName}, requested speed {choice.DisplayName}."));
            OpticalMediaCapacity medium = await new WindowsImapiBurner().GetMediaCapacityAsync(
                device.Id, OpticalBurnMediaKind.CdAudio, token);
            if (medium.WritableSectors <= 0)
                throw new IOException(Zh.T("当前盘片没有可用的空白 CD 容量。", "This disc has no blank CD capacity."));
            Append(Zh.F($"设备报告可写 {medium.WritableSectors:N0} 扇区。", $"The device reports {medium.WritableSectors:N0} writable sectors."));
            Append(Zh.T("空白盘容量检查通过。开始刻录时将核对音频和图案的写入格式。", "The blank disc has enough room. The write formats for audio and picture are checked when the burn starts."));
        });
    }

    private async Task RunAsync(string task, Func<CancellationToken, IProgress<CdExtraProgress>, Task> action)
    {
        if (_operation is not null) return;
        using CancellationTokenSource cancellation = new();
        _operation = cancellation; _editing.IsEnabled = false; _burn.IsEnabled = false; _cancel.IsEnabled = true;
        _progress.Value = 0;
        SetProgress(new(Zh.F($"正在{task}…", $"{task}…")));
        IProgress<CdExtraProgress> status = new Progress<CdExtraProgress>(update =>
        {
            if (_operation == cancellation) SetProgress(update);
        });
        string result = Zh.T("任务完成", "Task finished");
        bool finished = true;
        try
        {
            StartHistory(task);
            string? version = typeof(CdExtraWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            Append(Zh.F($"开始任务：{task}（{version}）", $"Task started: {task} ({version})"));
            await action(cancellation.Token, status);
        }
        catch (OperationCanceledException) { finished = false; result = Zh.T("任务已取消", "Task cancelled"); }
        catch (Exception e) { finished = false; result = Zh.T("任务未完成", "Task did not finish"); Append(result + Zh.T("：", ": ") + e); }
        finally
        {
            // Let already queued worker messages reach the log before closing its file.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            Append(result);
            EndHistory();
            _operation = null;
            _progress.IsIndeterminate = false;
            if (finished) _progress.Value = 100;
            _status.Text = result;
            _editing.IsEnabled = true;
            UpdateMediaActions();
            _cancel.IsEnabled = false;
            if (_refreshMediaAfterTask)
            {
                _refreshMediaAfterTask = false;
                _ = RefreshWriteSpeedsAsync();
            }
        }
    }

    private void SetProgress(CdExtraProgress update)
    {
        _progress.IsIndeterminate = update.Fraction is null;
        if (update.Fraction is double fraction)
        {
            _progress.Value = Math.Clamp(fraction, 0, 1) * 100;
            _status.Text = $"{update.Message} · {_progress.Value:F0}%";
        }
        else _status.Text = update.Message;
    }

    private void StartHistory(string task)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            string path = Path.Combine(LogDirectory, $"{stamp}_{task}_{Guid.NewGuid():N}.log");
            _historyLog = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Append(Zh.T("无法保存历史日志：", "Could not save the history log: ") + e.Message);
        }
    }

    private void EndHistory()
    {
        StreamWriter? log = _historyLog;
        _historyLog = null;
        try { log?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Append(Zh.T("无法保存历史日志：", "Could not save the history log: ") + e.Message);
        }
    }

    private void OpenHistory()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            OpenFileDialog dialog = new() { InitialDirectory = LogDirectory, Filter = Zh.T("CD Extra 日志|*.log", "CD Extra logs|*.log"), Title = Zh.T("选择历史日志", "Choose a history log") };
            if (dialog.ShowDialog(this) != true) return;
            using FileStream file = new(dialog.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(file);
            var box = new TextBox { Text = reader.ReadToEnd(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(16), FontSize = 12 };
            box.SetResourceReference(StyleProperty, "BareTextBox");
            box.SetResourceReference(FontFamilyProperty, "MonoFontFamily");
            string fileName = Path.GetFileName(dialog.FileName);
            Grid content = new();
            content.RowDefinitions.Add(new() { Height = new GridLength(32) });
            content.RowDefinitions.Add(new());
            content.Children.Add(new TitleBar { ProjectTitle = fileName, UseSystemWindowCommands = true });
            Grid.SetRow(box, 1);
            content.Children.Add(box);
            var view = new TransitionWindow
            {
                Owner = this, Title = fileName, Width = 760, Height = 520, MinWidth = 420, MinHeight = 260,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                UseLayoutRounding = true, SnapsToDevicePixels = true, Content = content,
            };
            WindowChrome.SetWindowChrome(view, new WindowChrome
            {
                CaptionHeight = 32, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(7),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            });
            view.SourceInitialized += (_, _) =>
            {
                WindowCorners.Apply(view);
                WindowCorners.EnableTransitions(new WindowInteropHelper(view).Handle);
            };
            view.SetResourceReference(FontFamilyProperty, "AppFontFamily");
            view.SetResourceReference(BackgroundProperty, "BackgroundBrush");
            view.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            view.ShowDialog();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Append(Zh.T("无法打开历史日志：", "Could not open the history log: ") + e.Message);
        }
    }

    private void Append(string text)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}";
        _log.AppendText(line + Environment.NewLine);
        _log.ScrollToEnd();
        try { _historyLog?.WriteLine(line); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            EndHistory();
            Append(Zh.T("无法继续保存历史日志：", "Could not keep saving the history log: ") + e.Message);
        }
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_operation is null) return;
        e.Cancel = true;
        Append(Zh.T("当前任务尚未结束。请先取消并等待设备操作返回，再关闭窗口。", "A task is still running. Cancel it and wait for the device operation to return before closing the window."));
    }
}
