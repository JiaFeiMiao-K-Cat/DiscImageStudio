using System;
using System.IO;
using System.Threading;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;
using DiscImageStudio.WinUI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace DiscImageStudio.WinUI;

/// <summary>WinUI front end sharing the command runner and application services.</summary>
internal static class Program
{
    internal static int ExitCode;
    internal static string? SmokeDirectory;

    [STAThread]
    private static int Main(string[] arguments)
    {
        try
        {
            if (arguments is ["--ui-smoke", var directory])
            {
                SmokeDirectory = Path.GetFullPath(directory);
                return RunDesktop();
            }
            if (arguments.Length > 0)
            {
                if (AttachConsole(0xffffffff))
                {
                    Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
                    Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
                }
                return UnifiedCommandRunner.Run(arguments);
            }
            return RunDesktop();
        }
        catch (Exception error)
        {
            return ReportFailure(error);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);

    internal static int RunDesktop()
    {
        DesktopStartupLog.Begin(SmokeDirectory);
        WindowsAppRuntimeBootstrap.Initialize(interactive: SmokeDirectory is null);
        return StartWinUI();
    }

    // Separate from RunDesktop so nothing WinUI is loaded before the runtime has been found.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int StartWinUI()
    {
        DesktopStartupLog.Stage("Initialize WinRT");
        WinRT.ComWrappersSupport.InitializeComWrappers();
        DesktopStartupLog.Stage("Start WinUI");
        Application.Start(_ =>
        {
            try
            {
                DesktopStartupLog.Stage("Create application on the UI dispatcher");
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new StudioApplication();
            }
            catch (Exception error)
            {
                // Returning a failed constructor through the WinRT callback discards the managed exception.
                Environment.Exit(ReportFailure(error));
            }
        });
        return ExitCode;
    }

    internal static int ReportFailure(Exception error)
    {
        DesktopStartupLog.Stage(error.ToString());
        if (SmokeDirectory is { } directory)
        {
            Validation.NativeSmoke.Write(directory, false, error.ToString());
            return 1;
        }
        System.Windows.MessageBox.Show(error.Message, "Disc Image Studio (WinUI)",
            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        return 1;
    }
}

internal sealed class StudioApplication : Application, Microsoft.UI.Xaml.Markup.IXamlMetadataProvider
{
    private Window? _window;
    private XamlControlsXamlMetaDataProvider? _metadata;
    private XamlControlsXamlMetaDataProvider Metadata => _metadata ??= new();

    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(Type type) => Metadata.GetXamlType(type);
    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(string name) => Metadata.GetXamlType(name);
    public Microsoft.UI.Xaml.Markup.XmlnsDefinition[] GetXmlnsDefinitions() => Metadata.GetXmlnsDefinitions();

    /// <summary>The WPF application object of this process. It is never run: WinUI owns the
    /// message loop, and WPF's dispatcher, timers and Application.Current (used by the shared
    /// view models) work through that same loop on this thread.</summary>
    internal static System.Windows.Application? Wpf { get; private set; }

    public StudioApplication()
    {
        // The saved theme becomes the application theme before any resource is read: the code
        // builds its brushes from Application resources, so they and the controls' own theme
        // brushes come from the same theme. (Only possible here, before the first window.)
        AppSettingsStore themeStore = Program.SmokeDirectory is { } themeDirectory
            ? new AppSettingsStore(Path.Combine(themeDirectory, "settings.json")) : new();
        switch (themeStore.Load().Theme)
        {
            case AppTheme.Dark: RequestedTheme = ApplicationTheme.Dark; break;
            case AppTheme.Light: RequestedTheme = ApplicationTheme.Light; break;
        }
        UnhandledException += (_, args) =>
        {
            args.Handled = true;
            // As the WPF AppHost: once the window is up, a fault is reported in the job log and a
            // toast and the app keeps running. Startup faults and smoke runs still end the process.
            if (_window is StudioWindow window && Program.SmokeDirectory is null)
            {
                ReportFault(window, args.Exception);
                return;
            }
            Program.ExitCode = Program.ReportFailure(args.Exception);
            Exit();
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            if (_window is not StudioWindow window || Program.SmokeDirectory is not null) return;
            args.SetObserved();
            // Raised on a finalizer thread; the log and toast live on the UI thread.
            window.DispatcherQueue.TryEnqueue(() => ReportFault(window, args.Exception));
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { OpenMainWindow(); }
        catch (Exception error)
        {
            Program.ExitCode = Program.ReportFailure(error);
            Exit();
        }
    }

    private static void ReportFault(StudioWindow window, Exception exception)
    {
        try { window.ReportUnhandledFault(exception); }
        catch
        {
            // The reporter itself must never throw out of an exception handler.
        }
    }

    private void OpenMainWindow()
    {
        DesktopStartupLog.Stage("Initialize XAML controls metadata");
        XamlControlsXamlMetaDataProvider.Initialize();
        DesktopStartupLog.Stage("Load WinUI controls resources");
        Resources ??= new ResourceDictionary();
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        DesktopStartupLog.Stage("Load application theme");
        NativePalette.Install(Resources);
        DesktopStartupLog.Stage("Create the WPF application object for the shared view models");
        Wpf = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        Wpf.DispatcherUnhandledException += (_, args) =>
        {
            if (_window is not StudioWindow window || Program.SmokeDirectory is not null) return;
            args.Handled = true;
            ReportFault(window, args.Exception);
        };
        AppSettingsStore store = Program.SmokeDirectory is { } isolated
            ? new AppSettingsStore(Path.Combine(isolated, "settings.json")) : new();
        AppSettings settings = store.Load();
        L.Initialize(settings.Language);
        TempFiles.TryConfigureCacheDirectory(Program.SmokeDirectory is { } output
            ? Path.Combine(output, "cache") : settings.CacheDirectory);
        DesktopStartupLog.Stage("Construct main window");
        StudioWindow window = new(settings, store);
        _window = window;
        DesktopStartupLog.Stage("Activate main window");
        _window.Activate();
        if (Program.SmokeDirectory is { } directory)
            _ = window.RunSmokeAsync(directory);
    }
}
