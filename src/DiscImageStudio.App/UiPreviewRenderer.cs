using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiscImageStudio.Core;
using DiscImageStudio.Services;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;

namespace DiscImageStudio;

internal static class UiPreviewRenderer
{
    internal static int Render(
        string outputPath,
        Workspace workspace = Workspace.Home,
        string? previewPath = null,
        string? liveInputPath = null,
        string? liveDisc = null,
        string? liveMode = null,
        int width = 1366,
        int height = 768,
        string? calibrationSessionPath = null,
        string? calibrationView = null,
        string? projectPath = null,
        string? projectDialog = null,
        bool presetDialog = false,
        bool expandJobDock = false,
        string? burnSource = null,
        bool expandDisclosure = false,
        int scrollOffset = 0,
        bool homeHover = false,
        bool projectUpdate = false,
        bool projectSave = false,
        bool tonePreview = false,
        string? burnProgress = null,
        string? theme = null,
        bool settingsDialog = false,
        string? settingsView = null,
        string? language = null,
        string? driveFixture = null,
        string? focusTarget = null,
        string? burnOutcome = null)
    {
        int minimumWidth = 800;
        if (width < minimumWidth || height < 600 || width > 4096 || height > 2160)
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "Snapshot dimensions must be at least 800×600 and at most 4096×2160.");
        AppTheme requestedTheme = theme?.ToLowerInvariant() switch
        {
            null or "" or "dark" => AppTheme.Dark,
            "light" => AppTheme.Light,
            "system" => AppTheme.System,
            _ => throw new ArgumentException("Snapshot theme must be dark, light or system.", nameof(theme)),
        };
        if (language is not (null or "zh-CN" or "zh-TW" or "en" or "ja" or "tr" or "es" or "cs" or "system"))
            throw new ArgumentException(
                "Snapshot language must be zh-CN, zh-TW, en, ja, tr, es, cs or system.", nameof(language));
        Application application = AppHost.CreateApplication(ShutdownMode.OnExplicitShutdown, requestedTheme,
            language ?? L.Chinese);
        if (settingsDialog)
        {
            return RenderSettingsDialog(outputPath, width, height, settingsView, application,
                new AppSettings { Theme = requestedTheme, Language = language ?? L.Chinese });
        }
        if (projectDialog is not null)
        {
            return RenderProjectDialog(outputPath, projectDialog, width, height, application);
        }
        if (presetDialog)
        {
            return RenderPresetSaveDialog(outputPath, application);
        }
        if (tonePreview)
        {
            // The tone module lives in the design page's right rail; its preview only renders
            // while that workspace is active.
            workspace = Workspace.Design;
        }
        // Snapshots always get a fixture probe: the default reports no drive, so a capture never
        // opens the workstation's recorder or renders hardware-dependent content.
        MainWindow window = new(new AppSettings(), new AppSettingsStore(),
            new SnapshotOpticalDriveProbe(driveFixture ?? "none"))
        {
            Width = width,
            Height = height,
            // The app ships maximized; snapshots need the exact requested client size, so
            // the XAML default is overridden here.
            WindowState = WindowState.Normal,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
        };
        window.ConfigureSnapshot(
            workspace,
            previewPath,
            liveInputPath,
            liveDisc,
            liveMode,
            projectPath,
            expandJobDock,
            burnSource);
        if (burnProgress is not null) window.ShowBurnProgressForSnapshot(burnProgress);
        if (burnOutcome is not null) window.ShowBurnOutcomeForSnapshot(burnOutcome);
        window.Show();
        window.UpdateLayout();
        if (driveFixture is "empty" or "cd" or "dvd" or "bd" or "error")
        {
            WaitForDriveProbe(window, TimeSpan.FromSeconds(10));
            if (driveFixture is "cd" or "dvd" or "bd")
            {
                // The disc rises on insertion; let the animation reach its rest position.
                PumpDispatcher(TimeSpan.FromMilliseconds(400));
                window.UpdateLayout();
            }
        }
        if (homeHover)
        {
            window.ShowHomeHoverForSnapshot();
            window.UpdateLayout();
        }
        if (!string.IsNullOrWhiteSpace(calibrationSessionPath))
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            try
            {
                Task loading = window.LoadCalibrationSnapshotAsync(calibrationSessionPath);
                Stopwatch stopwatch = Stopwatch.StartNew();
                while (!loading.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(60))
                {
                    DispatcherFrame frame = new();
                    DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start();
                    Dispatcher.PushFrame(frame);
                }
                if (!loading.IsCompleted) throw new TimeoutException("Calibration snapshot did not finish within the timeout.");
                loading.GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            window.UpdateLayout();
        }
        if (!string.IsNullOrWhiteSpace(calibrationView))
        {
            window.ConfigureCalibrationSnapshotView(calibrationView);
            window.UpdateLayout();
        }
        if (!string.IsNullOrWhiteSpace(liveInputPath))
        {
            WaitForLivePreview(window, TimeSpan.FromSeconds(30));
            window.UpdateLayout();
        }
        if (tonePreview)
        {
            WaitForTonePreview(window, TimeSpan.FromSeconds(90));
            window.UpdateLayout();
        }

        if (expandDisclosure)
        {
            window.ExpandDisclosureForSnapshot();
        }
        if (projectUpdate)
        {
            window.PlayProjectUpdateForSnapshot();
            window.UpdateLayout();
        }
        if (projectSave)
        {
            window.PlayProjectSaveForSnapshot();
            window.UpdateLayout();
        }

        window.ScrollWorkspace(scrollOffset);
        if (!string.IsNullOrWhiteSpace(focusTarget))
        {
            FocusElementForSnapshot(window, focusTarget);
        }

        return SaveWindowBitmap(window, outputPath, width, height, application);
    }

    /// <summary>Renders the project dialog standalone (create or edit mode) so the snapshot
    /// CLI can smoke-test its XAML without opening the main window.</summary>
    private static int RenderProjectDialog(
        string outputPath,
        string mode,
        int width,
        int height,
        Application application)
    {
        if (mode is not ("new" or "edit" or "bd"))
        {
            throw new ArgumentException("Project dialog snapshot mode must be new, edit or bd.");
        }

        DiscParametersState state = new();
        state.TryLoadPresets();
        OpticalDiscFamily family = mode switch
        {
            "edit" => OpticalDiscFamily.Dvd,
            "bd" => OpticalDiscFamily.BluRay,
            _ => OpticalDiscFamily.CompactDisc,
        };
        ProjectDialogViewModel viewModel = new(
            state,
            new ProjectDialogRequest(EditMode: mode == "edit", PreselectFamily: family));
        if (mode == "edit")
        {
            viewModel.Family = OpticalDiscFamily.Dvd;
            viewModel.Name = "示例工程";
            viewModel.InnerRadiusText = "24.0";
            viewModel.OuterRadiusText = "58.0";
            viewModel.SectorsText = "2295104";
            viewModel.PitchLinearText = "0.001";
        }

        Window window = new ProjectDialogWindow(viewModel)
        {
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
        };
        window.Show();
        window.UpdateLayout();
        return SaveWindowBitmap(window, outputPath, width, height, application);
    }

    /// <summary>Renders the settings window standalone. The store points at a throwaway file so
    /// a snapshot never reads or rewrites the workstation's real settings. The about category
    /// is the folded-in About page; the standalone about dialog no longer exists.</summary>
    private static int RenderSettingsDialog(
        string outputPath,
        int width,
        int height,
        string? view,
        Application application,
        AppSettings settings)
    {
        int category = view?.ToLowerInvariant() switch
        {
            null or "" or "general" => 0,
            "storage" => 1,
            "about" => 2,
            "cleanup" => 3,
            _ => throw new ArgumentException("Settings snapshot view must be general, storage, cleanup or about.", nameof(view)),
        };
        // The snapshot never saves, but keep its throwaway store beside the requested output
        // instead of the system temp folder.
        AppSettingsStore store = new(Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(outputPath))!,
            "disc-settings-snapshot-" + Guid.NewGuid().ToString("N") + ".json"));
        SettingsViewModel viewModel = new(settings, store);
        // Settings live inside the main window now; render the window with the page at rest.
        MainWindow window = new(settings, store, new SnapshotOpticalDriveProbe("none"))
        {
            Width = Math.Max(width, 800),
            Height = height,
            WindowState = WindowState.Normal,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
        };
        window.Show();
        window.UpdateLayout();
        window.ShowSettingsForSnapshot(viewModel, category);
        window.UpdateLayout();
        PumpDispatcher(TimeSpan.FromMilliseconds(120));
        return SaveWindowBitmap(window, outputPath, width, height, application);
    }

    /// <summary>Renders the preset-save dialog standalone so the snapshot CLI covers its XAML
    /// too. The window sizes itself to content, so the bitmap takes the laid-out size.</summary>
    private static int RenderPresetSaveDialog(
        string outputPath,
        Application application)
    {
        Window window = new PresetSaveWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
        };
        window.Show();
        window.UpdateLayout();
        return SaveWindowBitmap(
            window,
            outputPath,
            (int)Math.Ceiling(window.ActualWidth),
            (int)Math.Ceiling(window.ActualHeight),
            application);
    }

    private static int SaveWindowBitmap(
        Window window,
        string outputPath,
        int width,
        int height,
        Application application)
    {
        RenderTargetBitmap bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using FileStream output = new(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(output);
        window.Close();
        application.Shutdown();
        Console.WriteLine($"UI snapshot complete: output={fullPath}");
        return 0;
    }

    /// <summary>Moves keyboard focus to the element named --focus-target and pumps a frame
    /// so the shared FocusVisualStyle adorner paints into the capture. The ring renders only
    /// while the input manager believes the keyboard was the last input device, so the
    /// snapshot fakes a keyboard event before focusing — no scripted interaction produces
    /// the ring on its own.</summary>
    private static void FocusElementForSnapshot(Window window, string name)
    {
        FrameworkElement? target = FindNamedElement(window, name);
        if (target is null)
        {
            throw new ArgumentException($"--focus-target names no element '{name}' in the window tree.");
        }

        InputManager input = InputManager.Current;
        typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!
            .SetValue(input, input.PrimaryKeyboardDevice);

        if (!target.Focus())
        {
            throw new ArgumentException($"--focus-target '{name}' refused keyboard focus.");
        }

        window.UpdateLayout();
        PumpDispatcher(TimeSpan.FromMilliseconds(120));
    }

    private static FrameworkElement? FindNamedElement(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && element.Name == name)
        {
            return element;
        }

        // Grid share objects such as ColumnDefinition hang off the tree without being
        // Visuals, and VisualTreeHelper refuses them outright.
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            int visualCount = VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < visualCount; index++)
            {
                if (FindNamedElement(VisualTreeHelper.GetChild(root, index), name) is { } found)
                {
                    return found;
                }
            }
        }

        // Content inside collapsed surfaces (folded expanders, the toast backlog) leaves
        // the visual tree, so the logical tree gets a second pass over the same nodes.
        foreach (object logical in LogicalTreeHelper.GetChildren(root))
        {
            if (logical is DependencyObject node && FindNamedElement(node, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static void WaitForLivePreview(MainWindow window, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!window.IsLivePreviewReady && stopwatch.Elapsed < timeout)
        {
            DispatcherFrame frame = new();
            DispatcherTimer timer = new()
            {
                Interval = TimeSpan.FromMilliseconds(50),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        if (!window.IsLivePreviewReady)
        {
            throw new TimeoutException("Live preview did not finish within the snapshot timeout.");
        }
    }

    /// <summary>Pumps the dispatcher until the design page's tone module has a rendered disc
    /// preview; both the composite and the tone projection are produced by debounced timers,
    /// which need the frame loop to run.</summary>
    private static void WaitForTonePreview(MainWindow window, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!window.IsTonePreviewReady && stopwatch.Elapsed < timeout)
        {
            DispatcherFrame frame = new();
            DispatcherTimer timer = new()
            {
                Interval = TimeSpan.FromMilliseconds(50),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        if (!window.IsTonePreviewReady)
        {
            throw new TimeoutException("Tone preview did not finish within the snapshot timeout.");
        }
    }

    private static void WaitForDriveProbe(MainWindow window, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!window.IsDriveProbeReady && stopwatch.Elapsed < timeout)
        {
            DispatcherFrame frame = new();
            DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        if (!window.IsDriveProbeReady)
        {
            throw new TimeoutException("Drive probe did not finish within the snapshot timeout.");
        }
    }

    private static void PumpDispatcher(TimeSpan duration)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < duration)
        {
            DispatcherFrame frame = new();
            DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

}
