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
        }
        catch (Exception ex)
        {
            // Without a window the process would linger invisibly; log and exit instead.
            log.Error("Main window could not be created.", ex);
            Exit();
        }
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

        // Navigation + file system. Folder contents come from the real file system.
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IFolderContentProvider, PhysicalFolderContentProvider>();
        services.AddSingleton<IFileSystemService, FileSystemService>();
        services.AddSingleton<IFileOperationService, ShellFileOperationService>();
        services.AddSingleton<IFileClipboardService, FileClipboardService>();
        services.AddSingleton<IThumbnailService, ThumbnailService>();
        services.AddSingleton<IPreviewService, PreviewService>();
        services.AddSingleton<ISearchService, SearchService>();
        services.AddSingleton<IDuplicateFinder, DuplicateFinder>();
        services.AddSingleton<IStorageAnalyzer, StorageAnalyzer>();

        // Data
        services.AddSingleton<IMetadataStore, SqliteMetadataStore>();

        // View models
        services.AddTransient<FileBrowserViewModel>();
        services.AddSingleton<Func<FileBrowserViewModel>>(sp => () => sp.GetRequiredService<FileBrowserViewModel>());
        services.AddSingleton<NavigationViewModel>();
        services.AddSingleton<InspectorViewModel>();
        services.AddSingleton<HomeViewModel>();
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
