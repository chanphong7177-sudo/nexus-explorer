using Microsoft.UI.Dispatching;

namespace NexusExplorer.ViewModels;

/// <summary>Data for the Home dashboard. All of it is real (libraries, drives, SQLite favorites / recent).</summary>
public sealed partial class HomeViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly IFileSystemService _fileSystem;
    private readonly IMetadataStore _store;
    private readonly IAppLogger _log;
    private readonly DispatcherQueue _dispatcher;
    private int _loadVersion;

    public HomeViewModel(INavigationService navigation, IFileSystemService fileSystem, IMetadataStore store, IAppLogger log)
    {
        _navigation = navigation;
        _fileSystem = fileSystem;
        _store = store;
        _log = log;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        Greeting = BuildGreeting();

        _store.FavoritesChanged += (_, _) => _dispatcher.TryEnqueue(() => _ = LoadAsync());
        _store.RecentChanged += (_, _) => _dispatcher.TryEnqueue(() => _ = LoadRecentAsync());
    }

    public ObservableCollection<FileItemViewModel> Libraries { get; } = [];
    public ObservableCollection<FileItemViewModel> Drives { get; } = [];
    public ObservableCollection<FileItemViewModel> Favorites { get; } = [];
    public ObservableCollection<FileItemViewModel> Recent { get; } = [];

    [ObservableProperty] public partial string Greeting { get; set; }
    [ObservableProperty] public partial bool HasFavorites { get; set; }
    [ObservableProperty] public partial bool HasRecent { get; set; }

    public string TodayText => DateTime.Now.ToString("dddd, MMMM d");

    public async Task LoadAsync()
    {
        var version = ++_loadVersion;
        Greeting = BuildGreeting();
        try
        {
            if (Libraries.Count == 0)
            {
                foreach (var library in _navigation.Libraries)
                {
                    Libraries.Add(new FileItemViewModel(FileItemViewModel.FromLocation(library, note: library.Path)));
                }
            }

            var drives = await _fileSystem.GetDrivesAsync();
            var favorites = await _store.GetFavoritesAsync();
            if (version != _loadVersion)
            {
                return;
            }

            Drives.Clear();
            foreach (var drive in drives)
            {
                Drives.Add(new FileItemViewModel(FileItemViewModel.FromLocation(_navigation.FromDrive(drive), drive: drive)));
            }

            Favorites.Clear();
            foreach (var favorite in favorites)
            {
                Favorites.Add(new FileItemViewModel(FileItemViewModel.FromLocation(favorite.Location, favorite.Timestamp, favorite.Location.Path)));
            }

            HasFavorites = Favorites.Count > 0;
            await LoadRecentAsync();
        }
        catch (Exception ex)
        {
            _log.Error("Home dashboard failed to load.", ex);
        }
    }

    private async Task LoadRecentAsync()
    {
        try
        {
            var recent = await _store.GetRecentAsync(8);
            Recent.Clear();
            foreach (var entry in recent)
            {
                Recent.Add(new FileItemViewModel(FileItemViewModel.FromLocation(entry.Location, entry.Timestamp, Format.Relative(entry.Timestamp))));
            }

            HasRecent = Recent.Count > 0;
        }
        catch (Exception ex)
        {
            _log.Error("Recent locations failed to load.", ex);
        }
    }

    private static string BuildGreeting() => DateTime.Now.Hour switch
    {
        < 5 => "Good evening",
        < 12 => "Good morning",
        < 18 => "Good afternoon",
        _ => "Good evening",
    };
}
