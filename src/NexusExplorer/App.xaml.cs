using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace NexusExplorer;

/// <summary>Application entry: composes services, applies startup resources, opens the main window.</summary>
public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        Services = ConfigureServices();
        UnhandledException += OnUnhandledException;
    }

    public static new App Current => (App)Application.Current;

    public IServiceProvider Services { get; }

    public MainWindow? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var log = Services.GetRequiredService<IAppLogger>();
        log.Info("NEXUS Explorer starting.");

        Services.GetRequiredService<ISettingsService>().Load();
        Services.GetRequiredService<IThemeService>().ApplyStartupResources();

        try
        {
            MainWindow = Services.GetRequiredService<MainWindow>();
            MainWindow.Activate();
            var index = Services.GetRequiredService<ISearchIndexService>();
            MainWindow.Closed += (_, _) => index.Dispose();
            var transfers = Services.GetRequiredService<ITransferService>();
            MainWindow.Closed += (_, _) => transfers.Dispose();
            var history = Services.GetRequiredService<IOperationHistory>();
            transfers.JobStopped += (_, job) =>
            {
                if (TransferHistory.From(job) is { } record)
                {
                    history.Record(record);
                }
            };
            _ = transfers.InitializeAsync();
            if (!LaunchOptions.Current.IsSecondaryWindow)
            {
                StartUpdateCheck(log);

                // The indexer starts after the window is up and the first folder has loaded, at low priority.
                index.Start(TimeSpan.FromSeconds(15));
            }
            else
            {
                index.StartReadOnly();
            }
        }
        catch (Exception ex)
        {
            // Without a window the process would linger invisibly; log and exit instead.
            log.Error("Main window could not be created.", ex);
            Exit();
        }
    }

    /// <summary>Checks GitHub for a new version a few seconds after start, so it never slows down opening.</summary>
    private void StartUpdateCheck(IAppLogger log)
    {
        var updates = Services.GetRequiredService<IUpdateService>();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(8));
                await updates.CheckAsync(force: false);
            }
            catch (Exception ex)
            {
                log.Warn("Background update check failed.", ex);
            }
        });
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Infrastructure
        services.AddSingleton<IAppLogger, FileAppLogger>();
        services.AddSingleton<ISettingsService, JsonSettingsService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IShortcutService, ShortcutService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<ICommandUsageStore, SettingsCommandUsageStore>();
        services.AddSingleton<ICommandRegistry, CommandRegistry>();

        // Navigation + file system. Folder contents come from the real file system.
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IFolderContentProvider, PhysicalFolderContentProvider>();
        services.AddSingleton<IFileSystemService, FileSystemService>();
        services.AddSingleton<ShellFileOperationService>();
        services.AddSingleton<IFileOperationService, RecordingFileOperationService>(); // records every operation in the history
        services.AddSingleton<IFileClipboardService, FileClipboardService>();
        services.AddSingleton<IThumbnailService, ThumbnailService>();
        services.AddSingleton<IPreviewService, PreviewService>();
        services.AddSingleton<ISearchService, SearchService>();
        services.AddSingleton<IDuplicateFinder, DuplicateFinder>();
        services.AddSingleton<IStorageAnalyzer, StorageAnalyzer>();
        services.AddSingleton<ICleanupScanner, CleanupScanner>();

        // Data
        services.AddSingleton<INexusDatabase>(sp => new NexusDatabase(AppPaths.DatabaseFile, sp.GetRequiredService<IAppLogger>()));
        services.AddSingleton<IMetadataStore, SqliteMetadataStore>();
        services.AddSingleton<ISearchHistoryStore, SearchHistoryStore>();
        services.AddSingleton<ISearchIndexService, SearchIndexService>();

        // Transfer Center
        services.AddSingleton<IFileCopier, Win32FileCopier>();
        services.AddSingleton<IRecycleBin, ShellRecycleBin>();
        services.AddSingleton<TransferEngine>();
        services.AddSingleton<ITransferStore, TransferStore>();
        services.AddSingleton<ITransferService, TransferService>();

        // History and undo
        services.AddSingleton<IOperationHistory, OperationHistory>();
        services.AddSingleton(sp => new RecycleBinRestorer(sp.GetRequiredService<IAppLogger>()));
        services.AddSingleton<IUndoService, UndoService>();

        // View models
        services.AddTransient<FileBrowserViewModel>();
        services.AddSingleton<Func<FileBrowserViewModel>>(sp => () => sp.GetRequiredService<FileBrowserViewModel>());
        services.AddSingleton<NavigationViewModel>();
        services.AddSingleton<InspectorViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddTransient<SearchIndexViewModel>();
        services.AddSingleton<TransferCenterViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<MainViewModel>();

        // Windows
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Services.GetService<IAppLogger>()?.Error("Unhandled exception.", e.Exception);
        Services.GetService<INotificationService>()?.Show("Something went wrong", e.Message, NotificationSeverity.Error);
        e.Handled = true;
    }
}
