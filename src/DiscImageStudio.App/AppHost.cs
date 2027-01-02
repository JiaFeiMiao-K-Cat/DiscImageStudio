using System;
using System.Threading.Tasks;
using System.Windows;
using DiscImageStudio.Services;
using DiscImageStudio.Localization;

namespace DiscImageStudio;

internal static class AppHost
{
    internal static int Run(Guid? restartId = null)
    {
        AppSettingsStore store = new();
        AppSettings settings = store.Load();
        Application application = CreateApplication(ShutdownMode.OnMainWindowClose, settings.Theme, settings.Language);
        // New jobs must honor the saved cache folder; previously written files keep their
        // paths, which is why switching never migrates old cache.
        TempFiles.TryConfigureCacheDirectory(settings.CacheDirectory);
        MainWindow window = new(settings, store);
        if (restartId is { } id) window.ReceiveElevatedRestart(id);
        InstallFaultHandlers(application, window);
        return application.Run(window);
    }

    /// <summary>Installs the design-token theme at the application scope so every window,
    /// control template, and embedded UserControl can resolve resource lookups. The light
    /// palette overlays Tokens when requested; Controls is added last so its references see
    /// the finished order Tokens -> Light (optional) -> Controls.</summary>
    internal static Application CreateApplication(ShutdownMode shutdownMode, AppTheme theme = AppTheme.System,
        string language = L.SystemLanguage)
    {
        L.Initialize(language);
        Application application = new()
        {
            ShutdownMode = shutdownMode,
        };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Themes/Tokens.xaml", UriKind.Relative),
        });
        ThemeResolver.Apply(application, theme);
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Themes/Controls.xaml", UriKind.Relative),
        });
        return application;
    }

    /// <summary>Converts otherwise fatal dispatcher exceptions into a job-log entry plus an
    /// error toast, so one failing operation no longer kills the whole application.
    /// Unobserved task exceptions do not crash the runtime by default, but reporting them
    /// through the same channel keeps discarded-task failures from disappearing silently.</summary>
    private static void InstallFaultHandlers(Application application, MainWindow window)
    {
        void Report(Exception exception)
        {
            try
            {
                window.ReportUnhandledFault(exception);
            }
            catch
            {
                // The reporter itself must never throw out of an exception handler.
            }
        }

        application.DispatcherUnhandledException += (_, args) =>
        {
            Report(args.Exception);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            // This event arrives on a finalizer thread; the log and toast live on the UI
            // thread, so the report is marshalled instead of touching view-model state.
            window.Dispatcher.InvokeAsync(() => Report(args.Exception));
        };
    }
}
