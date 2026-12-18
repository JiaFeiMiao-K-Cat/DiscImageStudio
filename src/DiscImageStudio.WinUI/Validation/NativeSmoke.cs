using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using DiscImageStudio.ViewModels;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using Microsoft.UI.Xaml;

namespace DiscImageStudio.WinUI.Validation;

/// <summary>Runs only with --ui-smoke &lt;folder&gt;: opens the main window on a real desktop,
/// checks that the shared WPF view models work inside the WinUI message loop, writes
/// smoke.json and exits. Never touches a drive, project or the user's settings.</summary>
internal static class NativeSmoke
{
    internal static async Task RunAsync(StudioWindow window, string directory)
    {
        var checks = new List<string>();
        void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("smoke check failed: " + what);
            checks.Add(what);
        }
        try
        {
            await WaitAsync(() => window.Content is FrameworkElement { IsLoaded: true }, "the main window loads");
            checks.Add("the main window loads");
            Require(System.Windows.Application.Current is not null, "WPF Application.Current exists for the shared view models");

            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            bool invoked = false;
            _ = dispatcher.BeginInvoke(new Action(() => invoked = true));
            await WaitAsync(() => invoked, "a WPF Dispatcher.BeginInvoke runs inside the WinUI loop");
            checks.Add("a WPF Dispatcher.BeginInvoke runs inside the WinUI loop");

            int ticks = 0;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) => ticks++;
            timer.Start();
            await WaitAsync(() => ticks >= 3, "a WPF DispatcherTimer ticks inside the WinUI loop");
            timer.Stop();
            checks.Add("a WPF DispatcherTimer ticks inside the WinUI loop");

            Require(window.ShownWorkspace == Workspace.Home, "the app starts on Home");
            await WaitAsync(() => window.HomePage is { IsLoaded: true }, "the Home page loads");
            checks.Add("the Home page loads");
            Require(window.HomePage!.TemplateCount == window.Shell.Home.Templates.Count && window.HomePage.TemplateCount > 0,
                "Home shows every template card");
            Require(!window.SidebarShown, "the project sidebar stays hidden on the home screen");
            Require(Ui.Icon(MahApps.Metro.IconPacks.PackIconLucideKind.Disc3, 16) is Microsoft.UI.Xaml.Shapes.Path,
                "the WPF app's Lucide icons draw as WinUI paths");
            Require(Ui.FlipVertically("M1 2C3 4 5 -6 7 8L9 10") == "M1 -2C3 -4 5 6 7 -8L9 -10"
                && Ui.Icon(MahApps.Metro.IconPacks.PackIconLucideKind.TriangleAlert, 24) is Microsoft.UI.Xaml.Shapes.Path { Data: { } triangle }
                && Math.Abs(triangle.Bounds.Top + 916.6) < 1,
                "Lucide icons are flipped upright as the WPF PackIconLucide does (warning triangle apex on top)");
            Require(Services.StudioDialogs.CreateFileDialogOwner(WinRT.Interop.WindowNative.GetWindowHandle(window)) is not null,
                "the file dialogs get a WPF owner window");
            // The confirmation card: Cancel holds focus (Enter refuses), Escape refuses, and
            // the card answers only after its exit motion.
            Task<bool> asking = window.Dialogs.ConfirmAsync("smoke", "smoke", "OK");
            await WaitAsync(() => window.Dialogs.IsOpen, "a confirmation opens as the in-window card");
            checks.Add("a confirmation opens as the in-window card");
            await Task.Delay(300);
            Require(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(window.Content.XamlRoot) is Microsoft.UI.Xaml.Controls.Button { Content: string cancelText }
                && cancelText == DiscImageStudio.Localization.L.T("Xaml.Cancel"),
                "the confirmation focuses Cancel, so Enter refuses");
            window.Dialogs.CancelPending();
            await WaitAsync(() => asking.IsCompleted, "closing the confirmation refuses");
            Require(!asking.Result && !window.Dialogs.IsOpen, "closing the confirmation refuses");
            var segmentValue = 0;
            var segment = new Pages.Common.SegmentedControl(["a", "b"], () => segmentValue, v => segmentValue = v);
            Require(segment.Height == 32, "the segmented control keeps the WPF control height");
            Task creating = window.Shell.Home.NewProjectCommand.ExecuteAsync(null);
            await WaitAsync(() => window.Modal.IsOpen, "New project opens the project dialog");
            checks.Add("New project opens the project dialog");
            await Task.Delay(400);
            window.Modal.Close();
            await WaitAsync(() => !window.Modal.IsOpen && creating.IsCompleted, "cancelling the project dialog closes it and creates nothing");
            Require(window.Shell.CurrentProject is null, "cancelling the project dialog closes it and creates nothing");

            int folds = 0;
            window.SettingsSurface.Folded += (_, _) => folds++;
            Task settings = window.OpenSettingsAsync();
            await WaitAsync(() => window.SettingsSurface.IsOpen && !window.SettingsSurface.IsTransitioning
                && window.SettingsSurface.DisplayedProgress == 1, "settings open out of the gear and settle");
            checks.Add("settings open out of the gear and settle");
            Require(window.SettingsPage is { Content: Microsoft.UI.Xaml.Controls.Border { Background: Microsoft.UI.Xaml.Media.AcrylicBrush or Microsoft.UI.Xaml.Media.SolidColorBrush } },
                "settings sit on an acrylic (or solid) surface, not a transparent one");
            var page = window.SettingsPage!;
            int initialSize = page.ViewModel.GenerationCanvasSize;
            page.ViewModel.GenerationCanvasSize = initialSize == Imaging.RingImageQuality.GenerationSize
                ? Imaging.RingImageQuality.HighResolutionGenerationSize : Imaging.RingImageQuality.GenerationSize;
            Require(page.ViewModel.IsDirty, "the generation resolution participates in unsaved changes");
            page.ViewModel.GenerationCanvasSize = initialSize;
            Require(!page.ViewModel.IsDirty, "restoring the original resolution clears the dirty flag");
            page.SelectCategory(1);
            Require(page.Category == 1, "the storage category opens");
            page.RequestClose();
            await WaitAsync(() => settings.IsCompleted && !window.SettingsSurface.IsShown, "closing settings folds them back into the gear");
            checks.Add("closing settings folds them back into the gear");
            window.SettingsSurface.Close();
            Require(folds == 1, "closing a folded settings surface does not send a second completion");

            window.Shell.ShowToast("smoke", "toast", ToastKind.Info);
            await WaitAsync(() => window.Toasts.Count > 0, "a shell toast shows in the window");
            checks.Add("a shell toast shows in the window");

            await DesignChecksAsync(window, directory, checks);

            window.Shell.SelectWorkspace(Workspace.Preview);
            await WaitAsync(() => window.PreviewPage is { IsLoaded: true } page && page.RefreshButton.IsLoaded, "the preview page loads with its refresh footer");
            checks.Add("the preview page loads with its refresh footer");
            window.Shell.LivePreview.IsReadbackPreview = true;
            await WaitAsync(() => window.Shell.LivePreview.IsReadbackPreview, "the preview input switches to read-back");
            checks.Add("the preview input switches to read-back");
            window.Shell.LivePreview.IsReadbackPreview = false;

            window.Shell.SelectWorkspace(Workspace.Export);
            await WaitAsync(() => window.ExportPage is { IsLoaded: true }, "the export page loads");
            checks.Add("the export page loads");
            foreach (var family in new[] { DiscImageStudio.Core.OpticalDiscFamily.CompactDisc,
                         DiscImageStudio.Core.OpticalDiscFamily.Dvd, DiscImageStudio.Core.OpticalDiscFamily.BluRay })
                Require(Pages.Common.ColorArtworkControls.Illustration(family).Children.Count >= 7,
                    $"the {family} lighting guide includes both diagrams");
            window.Shell.State.CdUseRgbk = true;
            Require(window.Shell.Export.IsCdRgbk && window.Shell.Export.ShowCdCue
                && !window.Shell.Export.ShowCdAudioEncoding, "RGBK switches to a single WAV with optional CUE");
            window.Shell.State.CdUseRgbk = false;
            Require(window.ExportPage!.Header.Children.Count == 2, "the export header carries the stage rail");
            await WaitAsync(() => window.SidebarShown, "the project sidebar slides in beside a workspace page");
            checks.Add("the project sidebar slides in beside a workspace page");
            Require(window.SaveItem.IsLoaded && window.SaveItem.Label == DiscImageStudio.Localization.L.T("Xaml.Save")
                && window.SaveItem.IsEnabled == window.Shell.SaveProjectCommand.CanExecute(null),
                "the sidebar carries the Save entry, enabled with the save command");
            window.SaveTrail.Play();
            if (Motion.StudioTiming.Enabled)
            {
                await WaitAsync(() => window.SaveTrail.IsPlaying, "the save trail runs around the project header");
                await WaitAsync(() => !window.SaveTrail.IsPlaying, "the save trail finishes its single lap");
                checks.Add("the save trail runs one lap around the project header");
            }
            else Require(!window.SaveTrail.IsPlaying, "reduced motion suppresses the save trail");
            await WaitAsync(() => window.Dock.IsLoaded && window.Dock.Visibility == Visibility.Visible, "the job dock shows under a workspace page");
            checks.Add("the job dock shows under a workspace page");
            window.Shell.AppendLog("winui smoke log line\n");
            if (!window.Shell.IsJobDockExpanded) window.Shell.ToggleJobDockCommand.Execute(null);
            await WaitAsync(() => window.Dock.LogText.Contains("winui smoke log line"), "a log line reaches the expanded job dock");
            checks.Add("a log line reaches the expanded job dock");
            window.Shell.ToggleJobDockCommand.Execute(null);
            window.Shell.SelectWorkspace(Workspace.Burn);
            await WaitAsync(() => window.BurnPage is { IsLoaded: true } page && page.StartButton.IsLoaded, "the burn page loads with its start button");
            checks.Add("the burn page loads with its start button");
            Require(!window.BurnPage!.StartButton.IsEnabled, "burning stays disabled without a recorder and confirmation");

            window.Shell.SelectWorkspace(Workspace.Calibration);
            Require(window.ShownWorkspace == Workspace.Calibration, "the shell's workspace change switches the page");
            CalibrationViewModel calibration = window.Shell.Calibration;
            await WaitAsync(() => window.CalibrationPage is { IsLoaded: true } page && page.BackButton.IsLoaded
                && page.StepOne.IsExpanded == calibration.StepOneExpanded && page.StepOne.State == calibration.StepOneState,
                "the calibration page loads with its step accordion");
            checks.Add("the calibration page loads with its step accordion");
            Pages.Calibration.CalibrationPage calibrationPage = window.CalibrationPage!;
            await WaitAsync(() => calibrationPage.Canvas.OverlayCount > 0 || calibrationPage.Canvas.HasPhotoBitmap, "the calibration stage draws the target preview");
            checks.Add("the calibration stage draws the target preview");
            calibrationPage.Canvas.ZoomBy(1.3);
            Require(calibrationPage.Canvas.ViewDescription == "130%", "the stage toolbar zooms the photo canvas");
            calibrationPage.Canvas.ResetView();
            Require(calibrationPage.Canvas.ViewDescription == "100%", "fit to window resets the photo canvas");
            checks.Add("the stage toolbar zooms and fits the photo canvas");
            bool stepTwoWas = calibration.StepTwoExpanded;
            calibration.StepTwoExpanded = !stepTwoWas;
            await WaitAsync(() => calibrationPage.StepTwo.IsExpanded == !stepTwoWas, "a step card follows the view model's accordion state");
            checks.Add("a step card follows the view model's accordion state");
            calibration.StepTwoExpanded = stepTwoWas;
            window.Shell.SelectWorkspace(Workspace.Home);
            await WaitAsync(() => window.HomePage is { IsLoaded: true } && window.SidebarHidden,
                "the home page and sidebar finish their transition before closing");
            Write(directory, true, null, checks);
        }
        catch (Exception error)
        {
            Write(directory, false, error.ToString(), checks);
            Program.ExitCode = 1;
        }
        finally
        {
            // Close the window on its own queue after the last navigation, so the
            // normal Closed handlers can detach listeners before WinUI shuts down.
            window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, window.Close);
        }
    }

    /// <summary>The design page on the shared DesignViewModel: an imported picture becomes a
    /// layer row and a canvas image, selection shows the frame and the property panel, edits
    /// and reordering go through the view model. The layers are cleared afterwards.</summary>
    private static async Task DesignChecksAsync(StudioWindow window, string directory, List<string> checks)
    {
        void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("smoke check failed: " + what);
            checks.Add(what);
        }
        DesignViewModel design = window.Shell.Design;
        window.Shell.SelectWorkspace(Workspace.Design);
        await WaitAsync(() => window.DesignPage is { IsLoaded: true } page && page.Surface.ActualWidth > 0, "the design page loads with its canvas");
        checks.Add("the design page loads with its canvas");

        await WaitAsync(() => window.DesignPage!.Tone.IsLoaded && window.DesignPage.Tone.ActualWidth > 0, "the tone module is in the right rail");
        checks.Add("the tone module is in the right rail");

        string first = WritePicture(Path.Combine(directory, "design-a.png"), 0xFF2D7DD2);
        string second = WritePicture(Path.Combine(directory, "design-b.png"), 0xFFE07A1F);
        await design.ImportImagesAsync([first, second]);
        await WaitAsync(() => design.Layers.Count == 2 && window.DesignPage!.LayerRowCount == 2, "imported pictures become layer rows");
        checks.Add("imported pictures become layer rows");
        await WaitAsync(() => window.DesignPage!.Surface.VisibleImageCount == 2, "the canvas draws every layer image");
        checks.Add("the canvas draws every layer image");

        DesignLayerViewModel layer = design.Layers[0];
        design.SelectedLayer = layer;
        await WaitAsync(() => window.DesignPage!.Surface.HasSelectionFrame && window.DesignPage.ShowsProperties,
            "selecting a layer shows its frame and property panel");
        checks.Add("selecting a layer shows its frame and property panel");
        layer.TranslateXMm = 4.5;
        Require(design.Layers[0].TranslateXMm == 4.5, "a property edit reaches the shared layer");
        design.MoveLayer(layer, 2);
        Require(design.Layers[1] == layer, "reordering moves the layer in the shared stack");
        design.SelectedLayer = null;
        await WaitAsync(() => !window.DesignPage!.Surface.HasSelectionFrame, "clearing the selection removes the frame");
        checks.Add("clearing the selection removes the frame");
        design.ClearLayers();
        await WaitAsync(() => window.DesignPage!.LayerRowCount == 0, "clearing the layers empties the list");
        checks.Add("clearing the layers empties the list");
    }

    /// <summary>A small solid PNG written with WPF's encoder (the shared decoder reads it back).</summary>
    private static string WritePicture(string path, uint argb)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const int size = 64;
        var pixels = new uint[size * size];
        Array.Fill(pixels, argb);
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(size, size, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null, pixels, size * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static async Task WaitAsync(Func<bool> condition, string what)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
        if (!condition()) throw new TimeoutException("timed out: " + what);
    }

    internal static void Write(string directory, bool passed, string? error, IReadOnlyList<string>? checks = null)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "smoke.json"), JsonSerializer.Serialize(new
        {
            result = passed ? "passed" : "failed",
            version = typeof(NativeSmoke).Assembly.GetName().Version?.ToString(),
            os = Environment.OSVersion.VersionString,
            checks,
            error,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
