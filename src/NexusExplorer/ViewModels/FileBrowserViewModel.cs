using System.Collections.Concurrent;
using Microsoft.UI.Dispatching;

namespace NexusExplorer.ViewModels;

/// <summary>
/// State and behavior of one browser tab: current location, history, items, view mode,
/// sorting, filtering and selection.
/// </summary>
public sealed partial class FileBrowserViewModel : ObservableObject, IDisposable
{
    private readonly IFileSystemService _fileSystem;
    private readonly INavigationService _navigation;
    private readonly IMetadataStore _store;
    private readonly INotificationService _notifications;
    private readonly IAppLogger _log;
    private readonly IFileOperationService _operations;
    private readonly ITransferService _transfers;
    private readonly IFileClipboardService _clipboard;
    private readonly ISettingsService _settings;
    private readonly ISearchService _search;
    private readonly IDuplicateFinder _duplicateFinder;
    private readonly IStorageAnalyzer _storageAnalyzer;
    private readonly ICleanupScanner _cleanupScanner;
    private readonly NavigationHistory _history = new();

    private List<FileItemViewModel> _allItems = [];
    private List<FileItemViewModel> _selection = [];
    private CancellationTokenSource? _loadCts;

    /// <summary>Paths to select after the next reload (items just created, pasted or renamed).</summary>
    private HashSet<string>? _pendingSelection;

    // Live updates: one watcher for the folder on screen, coalesced into a single silent reload.
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _reloadTimer;
    private FileSystemWatcher? _watcher;
    private string? _watchedPath;
    private bool _disposed;

    public FileBrowserViewModel(
        IFileSystemService fileSystem,
        INavigationService navigation,
        IMetadataStore store,
        INotificationService notifications,
        ISettingsService settings,
        IFileOperationService operations,
        IFileClipboardService clipboard,
        ISearchService search,
        IDuplicateFinder duplicateFinder,
        IStorageAnalyzer storageAnalyzer,
        ICleanupScanner cleanupScanner,
        ISearchHistoryStore searchHistory,
        ISearchIndexService searchIndex,
        ITransferService transfers,
        IAppLogger log)
    {
        _settings = settings;
        _search = search;
        _searchHistory = searchHistory;
        _searchIndex = searchIndex;
        _transfers = transfers;
        _duplicateFinder = duplicateFinder;
        _storageAnalyzer = storageAnalyzer;
        _cleanupScanner = cleanupScanner;
        _operations = operations;
        _clipboard = clipboard;
        _fileSystem = fileSystem;
        _navigation = navigation;
        _store = store;
        _notifications = notifications;
        _log = log;
        CurrentLocation = navigation.Home;
        ViewMode = settings.Current.DefaultViewMode;
        SortField = SortField.Name;
        SearchText = string.Empty;

        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Browser tabs must be created on the UI thread.");
        _reloadTimer = _dispatcher.CreateTimer();
        _reloadTimer.Interval = TimeSpan.FromMilliseconds(350);
        _reloadTimer.IsRepeating = false;
        _reloadTimer.Tick += (_, _) => _ = ReloadAfterDiskChangeAsync();
    }

    /// <summary>Raised after a navigation completes (UI thread).</summary>
    public event EventHandler<Location>? Navigated;

    /// <summary>Raised when the selected items change.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised after the item list is rebuilt, so views can re-apply the selection.</summary>
    public event EventHandler? ItemsReloaded;

    /// <summary>Raised when an item should be renamed interactively (F2, menu, or right after "New folder").</summary>
    public event EventHandler<FileItemViewModel>? RenameRequested;

    /// <summary>Raised when the user asks to open a location in a new tab.</summary>
    public event EventHandler<Location>? OpenInNewTabRequested;

    /// <summary>
    /// Raised when the selection should be deleted (true = permanently). The view owns the guarded flow:
    /// one delete at a time, and a confirmation with Cancel focused before a permanent delete.
    /// </summary>
    public event EventHandler<bool>? DeleteRequested;

    /// <summary>Raised when the batch rename dialog should open for the selection.</summary>
    public event EventHandler? BatchRenameRequested;

    /// <summary>Raised when every item in the list should be selected (Ctrl+A, Command Center).</summary>
    public event EventHandler? SelectAllRequested;

    /// <summary>Raised when the visible item list should take keyboard focus.</summary>
    public event EventHandler? FocusItemsRequested;

    public ObservableCollection<FileItemViewModel> Items { get; } = [];
    public ObservableCollection<Location> Breadcrumb { get; } = [];
    public IReadOnlyList<FileItemViewModel> SelectedItems => _selection;
    public IReadOnlyList<FileItemViewModel> AllItems => _allItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Glyph), nameof(LocationPath), nameof(IsHome), nameof(IsBrowsing), nameof(IsLivePage), nameof(DateColumnHeader),
        nameof(IsSearchPage), nameof(IsDuplicatesPage), nameof(IsStoragePage), nameof(IsCleanupPage), nameof(IsItemsPage))]
    public partial Location CurrentLocation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGridView), nameof(IsListView), nameof(IsDetailsView), nameof(ViewModeText))]
    public partial ViewMode ViewMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameSortGlyph), nameof(DateSortGlyph), nameof(TypeSortGlyph), nameof(SizeSortGlyph))]
    public partial SortField SortField { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameSortGlyph), nameof(DateSortGlyph), nameof(TypeSortGlyph), nameof(SizeSortGlyph))]
    public partial bool SortDescending { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltering), nameof(EmptyTitle), nameof(EmptyMessage))]
    public partial string SearchText { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsSampleData { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>
    /// The second pane shown next to this one when the tab is in dual-pane mode. Owned and disposed
    /// by <see cref="MainViewModel"/>; always null on a second pane itself.
    /// </summary>
    public FileBrowserViewModel? SecondaryPane { get; set; }

    public string Title => CurrentLocation.Title;
    public string Glyph => CurrentLocation.Glyph;
    public string LocationPath => CurrentLocation.Path ?? CurrentLocation.Title;
    public bool IsHome => CurrentLocation.Kind == LocationKind.Home;
    public bool IsBrowsing => !IsHome;

    /// <summary>True for pages built from real data (This PC, Recent, Favorites).</summary>
    public bool IsLivePage => CurrentLocation.IsVirtual && !IsHome && !CurrentLocation.IsToolPage;

    public bool IsSearchPage => CurrentLocation.Kind == LocationKind.Search;
    public bool IsDuplicatesPage => CurrentLocation.Kind == LocationKind.Duplicates;
    public bool IsStoragePage => CurrentLocation.Kind == LocationKind.Storage;
    public bool IsCleanupPage => CurrentLocation.Kind == LocationKind.Cleanup;

    /// <summary>True when the page shows the normal item list (folders, This PC, search results...).</summary>
    public bool IsItemsPage => !IsHome && !IsDuplicatesPage && !IsStoragePage && !IsCleanupPage;

    /// <summary>True while a recursive search is still walking folders.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    /// <summary>Progress or summary line of the search page ("1,204 results in 3,512 folders").</summary>
    [ObservableProperty]
    public partial string? SearchStatusText { get; set; }

    /// <summary>Filters in the search text that were not understood, or null.</summary>
    [ObservableProperty]
    public partial string? SearchWarningText { get; set; }

    /// <summary>State of the duplicate finder page; created when that page is opened.</summary>
    [ObservableProperty]
    public partial DuplicatesViewModel? Duplicates { get; set; }

    /// <summary>State of the storage analyzer page; created when that page is opened.</summary>
    [ObservableProperty]
    public partial StorageViewModel? Storage { get; set; }

    /// <summary>State of the cleanup page; created when that page is opened.</summary>
    [ObservableProperty]
    public partial CleanupViewModel? Cleanup { get; set; }
    public bool IsFiltering => !string.IsNullOrWhiteSpace(SearchText);

    public bool IsGridView => ViewMode == ViewMode.Grid;
    public bool IsListView => ViewMode == ViewMode.List;
    public bool IsDetailsView => ViewMode == ViewMode.Details;
    public string ViewModeText => $"{ViewMode} view";

    public string DateColumnHeader => CurrentLocation.Kind switch
    {
        LocationKind.Recent => "Last visited",
        LocationKind.Favorites => "Date added",
        _ => "Date modified",
    };

    public string NameSortGlyph => SortGlyph(SortField.Name);
    public string DateSortGlyph => SortGlyph(SortField.DateModified);
    public string TypeSortGlyph => SortGlyph(SortField.Type);
    public string SizeSortGlyph => SortGlyph(SortField.Size);

    public string ItemCountText => IsHome ? string.Empty : IsFiltering
        ? $"{Items.Count:N0} of {Format.Count(_allItems.Count, "item")}"
        : Format.Count(Items.Count, "item");

    public int SelectionCount => _selection.Count;
    public bool HasSelection => _selection.Count > 0;

    public string SelectionText
    {
        get
        {
            if (_selection.Count == 0)
            {
                return string.Empty;
            }

            var bytes = _selection.Where(i => i.Model.Kind == FileItemKind.File).Sum(i => i.Model.SizeBytes ?? 0);
            var text = $"{_selection.Count:N0} selected";
            return bytes > 0 ? $"{text}  ·  {Format.Bytes(bytes)}" : text;
        }
    }

    public string EmptyTitle => IsFiltering
        ? "No matches"
        : CurrentLocation.Kind switch
        {
            LocationKind.Search => IsSearching ? "Searching…" : "No results",
            LocationKind.Favorites => "No favorites yet",
            LocationKind.Recent => "Nothing visited yet",
            _ => "This folder is empty",
        };

    public string EmptyMessage => IsFiltering
        ? $"Nothing in this folder matches “{SearchText}”."
        : CurrentLocation.Kind switch
        {
            LocationKind.Favorites => "Right-click a library or drive and choose “Add to Favorites”.",
            LocationKind.Recent => "Libraries and drives you open appear here.",
            LocationKind.Search => IsSearching ? string.Empty : $"Nothing under “{Path.GetFileName(Path.TrimEndingDirectorySeparator(CurrentLocation.Path ?? string.Empty))}” matches “{CurrentLocation.Query}”. Check the spelling, or try fewer filters.",
            _ => string.Empty,
        };

    public bool CanGoBack => _history.CanGoBack;
    public bool CanGoForward => _history.CanGoForward;
    public bool CanGoUp => _navigation.GetParent(CurrentLocation) is not null;

    /// <summary>Navigates to <paramref name="location"/> and records it in history.</summary>
    public Task NavigateAsync(Location location)
    {
        _history.Navigate(location);
        return LoadAsync(location);
    }

    [RelayCommand]
    private Task Navigate(Location? location) => location is null ? Task.CompletedTask : NavigateAsync(location);

    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private Task GoBack() => _history.GoBack() is { } target ? LoadAsync(target) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanGoForward), AllowConcurrentExecutions = true)]
    private Task GoForward() => _history.GoForward() is { } target ? LoadAsync(target) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanGoUp), AllowConcurrentExecutions = true)]
    private Task GoUp() => _navigation.GetParent(CurrentLocation) is { } parent ? NavigateAsync(parent) : Task.CompletedTask;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Refresh() => LoadAsync(CurrentLocation, preserveFilter: true);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task GoHome() => NavigateAsync(_navigation.Home);

    [RelayCommand]
    private void SetViewMode(ViewMode mode)
    {
        ViewMode = mode;
        // Re-raise even when unchanged so toggle buttons snap back to the active mode.
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsListView));
        OnPropertyChanged(nameof(IsDetailsView));
    }

    public void ShowGrid() => SetViewMode(ViewMode.Grid);
    public void ShowList() => SetViewMode(ViewMode.List);
    public void ShowDetails() => SetViewMode(ViewMode.Details);

    /// <summary>Sorts by <paramref name="field"/>; repeating the same field flips the direction.</summary>
    public void SortBy(SortField field)
    {
        if (SortField == field)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortField = field;
            SortDescending = field is SortField.DateModified or SortField.Size;
        }

        ApplyView();
    }

    public void NavigateToBreadcrumb(int index)
    {
        if (index >= 0 && index < Breadcrumb.Count && !Breadcrumb[index].IsSameAs(CurrentLocation))
        {
            _ = NavigateAsync(Breadcrumb[index]);
        }
    }

    /// <summary>Opens an item: containers navigate in this tab, files open with their default app.</summary>
    public void Open(FileItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.Model.Target is { } target)
        {
            _ = NavigateAsync(target);
        }
        else if (item.Model.Kind == FileItemKind.File)
        {
            _ = OpenFileAsync(item.Model);
        }
    }

    private async Task OpenFileAsync(FileItem file)
    {
        var result = await _fileSystem.OpenFileAsync(file.FullPath);
        if (!result.Succeeded)
        {
            _notifications.Show($"Couldn’t open “{file.Name}”", result.Error ?? "Unknown error.", NotificationSeverity.Error);
        }
    }

    /// <summary>Shows the item (or the current folder) selected in Windows Explorer.</summary>
    public async Task RevealInExplorerAsync(FileItemViewModel? item)
    {
        var path = item?.Model.FullPath ?? CurrentLocation.Path;
        if (string.IsNullOrEmpty(path) || item?.IsSample == true)
        {
            return;
        }

        var result = await _fileSystem.RevealInExplorerAsync(path, selectItem: item is not null);
        if (!result.Succeeded)
        {
            _notifications.Show("Couldn’t open Windows Explorer", result.Error ?? "Unknown error.", NotificationSeverity.Error);
        }
    }

    public void OpenInNewTab(FileItemViewModel? item)
    {
        if (item?.Model.Target is { } target)
        {
            OpenInNewTabRequested?.Invoke(this, target);
        }
    }

    public void UpdateSelection(IEnumerable<FileItemViewModel> items)
    {
        _selection = items.ToList();
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSearchTextChanged(string value) => ApplyView();

    /// <param name="silent">
    /// Background reload after a change on disk: no spinner, no entrance animation, no history or
    /// "recent" bookkeeping, and the current selection is kept.
    /// </param>
    private async Task LoadAsync(Location location, bool preserveFilter = false, bool silent = false)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var token = cts.Token;

        var changedLocation = !location.IsSameAs(CurrentLocation);
        CurrentLocation = location;
        if (!preserveFilter && changedLocation)
        {
            SearchText = string.Empty;
        }

        UpdateBreadcrumb();
        NotifyNavigationState();
        if (changedLocation)
        {
            StopWatching();
        }

        // Reloading the same folder keeps the selection (by path, since item view models are rebuilt).
        var keepSelection = _pendingSelection
            ?? (changedLocation ? null : new HashSet<string>(_selection.Select(i => i.Model.FullPath), StringComparer.OrdinalIgnoreCase));
        _pendingSelection = null;

        ErrorMessage = null;
        IsLoading = !silent;
        IsSearching = false;
        SearchStatusText = null;
        SearchWarningText = null;
        if (changedLocation || !location.IsToolPage)
        {
            Duplicates?.Cancel();
            Storage?.Cancel();
            Cleanup?.Cancel();
            Duplicates = null;
            Storage = null;
            Cleanup = null;
        }

        try
        {
            IReadOnlyList<FileItem> items;
            var sample = false;
            switch (location.Kind)
            {
                case LocationKind.Home:
                    items = [];
                    break;
                case LocationKind.ThisPC:
                    items = await BuildThisPcAsync(token);
                    break;
                case LocationKind.Recent:
                    items = (await _store.GetRecentAsync(100, token))
                        .Select(r => FileItemViewModel.FromLocation(r.Location, r.Timestamp, Format.Count(r.VisitCount, "visit")))
                        .ToList();
                    break;
                case LocationKind.Favorites:
                    items = (await _store.GetFavoritesAsync(token))
                        .Select(f => FileItemViewModel.FromLocation(f.Location, f.Timestamp, f.Location.Path))
                        .ToList();
                    break;
                case LocationKind.Search:
                    items = await RunSearchAsync(location, token);
                    break;
                case LocationKind.Duplicates:
                    items = [];
                    Duplicates ??= new DuplicatesViewModel(location.Path!, _duplicateFinder, _operations, _notifications, _settings, _log);
                    _ = Duplicates.ScanAsync();
                    break;
                case LocationKind.Storage:
                    items = [];
                    Storage ??= new StorageViewModel(location.Path!, _storageAnalyzer, _settings);
                    _ = Storage.ScanAsync();
                    break;
                case LocationKind.Cleanup:
                    items = [];
                    Cleanup ??= new CleanupViewModel(location.Path!, _cleanupScanner, _operations, _notifications, _settings, _log);
                    _ = Cleanup.ScanAsync();
                    break;
                default:
                    var listing = await _fileSystem.GetFolderContentsAsync(location, token);
                    items = listing.Items;
                    sample = listing.IsSample;
                    break;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            // Search results were already turned into view models while they streamed in.
            if (location.Kind != LocationKind.Search)
            {
                _allItems = items.Select(i => new FileItemViewModel(i)).ToList();
            }

            IsSampleData = sample;
            UpdateSelection(keepSelection is null ? [] : _allItems.Where(i => keepSelection.Contains(i.Model.FullPath)));
            ApplyView();
            ItemsReloaded?.Invoke(this, EventArgs.Empty);

            if (!sample && location.IsPhysical)
            {
                Watch(location);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _log.Error($"Failed to load {location.Key}.", ex);
            ErrorMessage = DescribeLoadError(location, ex);
            StopWatching();
            _allItems = [];
            IsSampleData = false;
            ApplyView();
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                IsLoading = false;
            }
        }

        if (!silent)
        {
            Navigated?.Invoke(this, location);
        }
    }

    /// <summary>
    /// Runs the recursive search of a search page. Results stream into <see cref="Items"/> while the
    /// walk goes on; the method returns once it finishes and the caller sorts the final list.
    /// </summary>
    private async Task<IReadOnlyList<FileItem>> RunSearchAsync(Location location, CancellationToken token)
    {
        _allItems = [];
        Items.Clear();
        IsEmpty = false;
        IsSampleData = false;

        var query = SearchQuery.Parse(location.Query ?? string.Empty);
        var scope = SearchScope.Decode(location.Scope);
        NotifySearchChips();
        SearchWarningText = query.Warnings.Count > 0 ? string.Join("  ·  ", query.Warnings) : null;
        SearchInterpretationText = query.Interpretation is { Length: > 0 } reading ? $"Showing {reading}" : null;
        SearchSourceText = null;
        UpdateIndexOffer(scope);
        if (query.IsEmpty || scope.IsEmpty)
        {
            SearchStatusText = "Type a name or a filter such as kind:image, size:>10mb, modified:week or “PDFs this month”, then press Enter.";
            return [];
        }

        IsSearching = true;
        SearchStatusText = "Searching…";
        OnPropertyChanged(nameof(EmptyTitle));

        // Batches arrive on a worker thread. They are queued and drained on the UI thread, at most one
        // drain pending at a time, so a burst of matches costs one UI update instead of dozens.
        var pending = new ConcurrentQueue<IReadOnlyList<FileItem>>();
        var drainQueued = 0;
        var term = SearchText.Trim();

        void Drain()
        {
            Interlocked.Exchange(ref drainQueued, 0);
            if (token.IsCancellationRequested)
            {
                return;
            }

            while (pending.TryDequeue(out var batch))
            {
                foreach (var item in batch)
                {
                    var vm = new FileItemViewModel(item);
                    _allItems.Add(vm);
                    if (term.Length == 0 || vm.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))
                    {
                        Items.Add(vm);
                    }
                }
            }

            SearchStatusText = $"Searching…  {Format.Count(_allItems.Count, "result")} so far";
            OnPropertyChanged(nameof(ItemCountText));
        }

        try
        {
            var request = new SearchRequest(scope, query, _settings.Current.ShowHiddenItems);
            var summary = await _search.SearchAsync(request, batch =>
            {
                pending.Enqueue(batch);
                if (Interlocked.Exchange(ref drainQueued, 1) == 0)
                {
                    _dispatcher.TryEnqueue(Drain);
                }
            }, token);

            token.ThrowIfCancellationRequested();
            Drain();

            SearchStatusText = DescribeSearchSummary(summary, query);
            _log.Info($"Search in {scope.Describe()}: {summary.Matches} matches, {summary.IndexedFolders} indexed + {summary.LiveFolders} live scopes, {summary.FoldersScanned} folders, {summary.Elapsed.TotalMilliseconds:0} ms.");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsSearching = false;
            }
        }

        return [];
    }

    /// <summary>Opens a recursive search for <paramref name="text"/> under the current folder (or the folder being searched).</summary>
    /// <remarks>
    /// On a search page the search keeps its scope. Where there is no folder on screen (Home, Recent…)
    /// it searches every indexed location instead, if any.
    /// </remarks>
    public void SearchHere(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (IsSearchPage && !CurrentSearchScope.IsEmpty)
        {
            OpenSearch(CurrentSearchScope, text);
            return;
        }

        var scope = CurrentLocation.IsToolPage && CurrentLocation.Path is { } toolPath
            ? _navigation.FromPath(toolPath)
            : CurrentLocation;
        if (scope.Path is not null)
        {
            OpenSearch(SearchScope.ForFolder(scope.Path), text);
        }
        else if (_searchIndex.Roots.Count > 0)
        {
            OpenSearch(SearchScope.Indexed, text);
        }
        else
        {
            _notifications.Show(
                "Open a folder to search",
                "Search looks inside the folder on screen and all its subfolders. To search from anywhere, add folders to the search index (Command Center: “Manage search index”).",
                NotificationSeverity.Informational);
        }
    }

    /// <summary>Opens the duplicate finder, storage analyzer or cleanup page for the folder on screen (or <paramref name="folder"/>).</summary>
    public void OpenTool(LocationKind kind, FileItemViewModel? folder = null)
    {
        var scope = folder?.Model.Target ?? (CurrentLocation.IsToolPage && CurrentLocation.Path is { } toolPath ? _navigation.FromPath(toolPath) : CurrentLocation);
        if (scope.Path is null)
        {
            _notifications.Show("Open a folder first", "This tool works on a folder or a drive.", NotificationSeverity.Informational);
            return;
        }

        _ = NavigateAsync(kind switch
        {
            LocationKind.Duplicates => _navigation.Duplicates(scope.Path),
            LocationKind.Cleanup => _navigation.Cleanup(scope.Path),
            _ => _navigation.Storage(scope.Path),
        });
    }

    /// <summary>Opens the cleanup page for the user's temp folder (%TEMP%).</summary>
    public void OpenTempCleanup() => _ = NavigateAsync(_navigation.Cleanup(_cleanupScanner.UserTempFolder));

    /// <summary>Cleanup page: opens the folder that holds <paramref name="path"/>, with it selected.</summary>
    public void OpenCleanupItem(string path)
    {
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { } folder)
        {
            _pendingSelection = new HashSet<string>([path], StringComparer.OrdinalIgnoreCase);
            _ = NavigateAsync(_navigation.FromPath(folder));
        }
    }

    /// <summary>Storage analyzer: a folder row drills down into its own analysis, a file row opens its folder with the file selected.</summary>
    public void OpenStorageRow(StorageRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.IsFolder)
        {
            _ = NavigateAsync(_navigation.Storage(row.FullPath));
        }
        else if (Path.GetDirectoryName(row.FullPath) is { } folder)
        {
            _pendingSelection = new HashSet<string>([row.FullPath], StringComparer.OrdinalIgnoreCase);
            _ = NavigateAsync(_navigation.FromPath(folder));
        }
    }

    /// <summary>Search results: opens the folder that contains <paramref name="item"/>, with the item selected.</summary>
    public void OpenContainingFolder(FileItemViewModel item)
    {
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.Model.FullPath)) is { } folder)
        {
            _pendingSelection = new HashSet<string>([item.Model.FullPath], StringComparer.OrdinalIgnoreCase);
            _ = NavigateAsync(_navigation.FromPath(folder));
        }
    }

    /// <summary>Shows <paramref name="path"/> selected in Windows Explorer.</summary>
    public async Task RevealPathAsync(string path)
    {
        var result = await _fileSystem.RevealInExplorerAsync(path, selectItem: true);
        if (!result.Succeeded)
        {
            _notifications.Show("Couldn’t open Windows Explorer", result.Error ?? "Unknown error.", NotificationSeverity.Error);
        }
    }

    private static string DescribeLoadError(Location location, Exception ex) => ex switch
    {
        UnauthorizedAccessException =>
            $"You don’t have permission to open “{location.Title}”. Windows protects some system folders; try running as administrator only if you trust what is inside.",
        DirectoryNotFoundException or DriveNotFoundException =>
            $"“{location.Title}” no longer exists or its drive is not connected.",
        PathTooLongException =>
            $"The path to “{location.Title}” is too long to open.",
        IOException io when (io.HResult & 0xFFFF) == 21 =>
            $"The drive for “{location.Title}” is not ready. Insert the disc or reconnect the device, then refresh.",
        _ => $"“{location.Title}” could not be opened. {ex.Message}",
    };

    private async Task<IReadOnlyList<FileItem>> BuildThisPcAsync(CancellationToken token)
    {
        var result = new List<FileItem>();
        foreach (var library in _navigation.Libraries)
        {
            result.Add(FileItemViewModel.FromLocation(library, note: library.Path));
        }

        var drives = await _fileSystem.GetDrivesAsync(token);
        foreach (var drive in drives)
        {
            result.Add(FileItemViewModel.FromLocation(_navigation.FromDrive(drive), drive: drive));
        }

        return result;
    }

    private void ApplyView()
    {
        IEnumerable<FileItemViewModel> query = _allItems;
        if (IsFiltering)
        {
            var term = SearchText.Trim();
            query = query.Where(i => i.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        }

        // Virtual pages keep their natural order (libraries before drives, most recent first).
        // Search results are real files, so they sort like a folder.
        if (!CurrentLocation.IsVirtual || IsSearchPage)
        {
            query = Sort(query);
        }

        Items.Clear();
        foreach (var item in query)
        {
            Items.Add(item);
        }

        IsEmpty = Items.Count == 0 && !IsHome && ErrorMessage is null;
        OnPropertyChanged(nameof(ItemCountText));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private IEnumerable<FileItemViewModel> Sort(IEnumerable<FileItemViewModel> items)
    {
        // Containers always come first, like Windows Explorer.
        var ordered = items.OrderByDescending(i => i.IsContainer);
        Func<FileItemViewModel, object?> key = SortField switch
        {
            SortField.DateModified => i => i.Model.DateModified,
            SortField.Type => i => i.Model.TypeName,
            SortField.Size => i => i.Model.SizeBytes ?? -1,
            _ => i => i.Name,
        };

        var comparer = SortField is SortField.Name or SortField.Type
            ? Comparer<object?>.Create((a, b) => string.Compare(a as string, b as string, StringComparison.CurrentCultureIgnoreCase))
            : Comparer<object?>.Default;

        ordered = SortDescending ? ordered.ThenByDescending(key, comparer) : ordered.ThenBy(key, comparer);
        return SortField == SortField.Name ? ordered : ordered.ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private void UpdateBreadcrumb()
    {
        Breadcrumb.Clear();
        foreach (var segment in _navigation.GetBreadcrumb(CurrentLocation))
        {
            Breadcrumb.Add(segment);
        }
    }

    private void NotifyNavigationState()
    {
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
    }

    private string SortGlyph(SortField field) =>
        SortField != field ? string.Empty : SortDescending ? "" : "";

    /// <summary>Re-resolves the current location's display names (e.g. after drive labels are detected).</summary>
    public void RelabelLocation()
    {
        if (CurrentLocation.Path is { } path && CurrentLocation.Kind is LocationKind.Drive or LocationKind.Folder)
        {
            var fresh = _navigation.FromPath(path);
            if (fresh.Title != CurrentLocation.Title || fresh.Glyph != CurrentLocation.Glyph)
            {
                CurrentLocation = fresh;
            }
        }

        UpdateBreadcrumb();
    }

    // ----- File operations (Milestone 3) --------------------------------------------------

    /// <summary>True when the tab shows a real folder whose contents can be changed.</summary>
    public bool CanModifyFolder => CurrentLocation.IsPhysical && !IsSampleData && ErrorMessage is null && !IsLoading;

    /// <summary>Selected real files and folders (not location shortcuts, drives or sample items).</summary>
    public IReadOnlyList<string> SelectedPaths =>
        _selection.Where(IsOperable).Select(i => i.Model.FullPath).ToList();

    public static bool IsOperable(FileItemViewModel item) =>
        !item.IsSample && item.Model.Kind is FileItemKind.File or FileItemKind.Folder;

    public async Task CopySelectionAsync(bool cut)
    {
        var paths = SelectedPaths;
        if (paths.Count == 0)
        {
            return;
        }

        if (await _clipboard.SetAsync(paths, cut))
        {
            var verb = cut ? "Cut" : "Copied";
            _notifications.Show($"{verb} {Format.Count(paths.Count, "item")}", "Paste with Ctrl+V here or in Windows Explorer.", NotificationSeverity.Informational);
        }
    }

    public bool ClipboardHasFiles => _clipboard.HasFiles;

    public async Task PasteAsync()
    {
        if (!CanModifyFolder || CurrentLocation.Path is not { } destination)
        {
            return;
        }

        var content = await _clipboard.GetAsync();
        if (content is null)
        {
            _notifications.Show("Nothing to paste", "Copy or cut files first.", NotificationSeverity.Informational);
            return;
        }

        if (content.IsCut && content.Paths.All(p => string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)), Path.TrimEndingDirectorySeparator(destination), StringComparison.OrdinalIgnoreCase)))
        {
            // Pasting a cut item back into its own folder changes nothing; keep the clipboard for the real target.
            _notifications.Show("Already in this folder", "Open the destination folder, then paste.", NotificationSeverity.Informational);
            return;
        }

        var result = await TransferAsync(content.Paths, destination, content.IsCut);
        if (result.Succeeded && content.IsCut)
        {
            // Like Explorer: a cut can be pasted once.
            _clipboard.Clear();
        }
    }

    /// <summary>
    /// Copies or moves <paramref name="sources"/> into <paramref name="destination"/> (paste and drop).
    /// Goes to the Transfer Center queue and returns once queued; the folder refreshes when it finishes.
    /// With "Use the Windows copy dialog" on, Windows does it as before.
    /// </summary>
    public async Task<FileOperationResult> TransferAsync(IReadOnlyList<string> sources, string destination, bool move)
    {
        if (!_settings.Current.UseWindowsCopyEngine)
        {
            var job = _transfers.Enqueue(move ? TransferKind.Move : TransferKind.Copy, sources, destination);
            _ = RefreshWhenTransferStopsAsync(job, destination);
            return FileOperationResult.Ok();
        }

        var result = move
            ? await _operations.MoveAsync(sources, destination)
            : await _operations.CopyAsync(sources, destination);
        await AfterOperationAsync(result, move ? "Couldn’t move" : "Couldn’t copy",
            string.Equals(destination, CurrentLocation.Path, StringComparison.OrdinalIgnoreCase)
                ? sources.Select(s => Path.Combine(destination, Path.GetFileName(Path.TrimEndingDirectorySeparator(s))))
                : null);
        return result;
    }

    private async Task RefreshWhenTransferStopsAsync(TransferJob job, string destination)
    {
        try
        {
            await _transfers.WhenStoppedAsync(job);
            if (_disposed)
            {
                return;
            }

            var here = CurrentLocation.Path;
            var affected = string.Equals(here, destination, StringComparison.OrdinalIgnoreCase)
                || (job.Kind == TransferKind.Move && job.Sources.Any(s => string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), here, StringComparison.OrdinalIgnoreCase)));
            if (affected || IsSearchPage)
            {
                var created = job.Results
                    .Where(r => r.Action != TransferItemAction.FolderCreated || job.Sources.Contains(r.Source, StringComparer.OrdinalIgnoreCase))
                    .Select(r => r.Destination)
                    .Where(d => string.Equals(Path.GetDirectoryName(d), here, StringComparison.OrdinalIgnoreCase));
                await AfterOperationAsync(FileOperationResult.Ok(), string.Empty, created.ToList());
            }
        }
        catch (Exception ex)
        {
            _log.Warn("Refresh after a transfer failed.", ex);
        }
    }

    public async Task DeleteSelectionAsync(bool permanent)
    {
        var paths = SelectedPaths;
        if (paths.Count == 0)
        {
            return;
        }

        var result = await _operations.DeleteAsync(paths, useRecycleBin: !permanent);
        await AfterOperationAsync(result, "Couldn’t delete", null);
        if (result.Succeeded)
        {
            var where = permanent ? "Permanently deleted" : "Moved to the Recycle Bin";
            _notifications.Show(where, Format.Count(paths.Count, "item"), NotificationSeverity.Success);
        }
    }

    /// <summary>Renames an item. Returns null on success, otherwise the reason to show.</summary>
    public async Task<string?> RenameAsync(FileItemViewModel item, string newName)
    {
        var result = await _operations.RenameAsync(item.Model.FullPath, newName);
        if (result.Cancelled)
        {
            return null;
        }

        if (!result.Succeeded)
        {
            return result.Error;
        }

        await AfterOperationAsync(result, "Couldn’t rename", result.AffectedPaths);
        return null;
    }

    public string? ValidateName(string name) => _operations.ValidateName(name.Trim());

    public Task CreateFolderAsync() => CreateItemAsync("New folder", isFolder: true);

    public Task CreateTextFileAsync() => CreateItemAsync("New Text Document.txt", isFolder: false);

    private async Task CreateItemAsync(string baseName, bool isFolder)
    {
        if (!CanModifyFolder || CurrentLocation.Path is not { } folder)
        {
            return;
        }

        var name = _operations.GetUniqueName(folder, baseName);
        var result = isFolder
            ? await _operations.CreateFolderAsync(folder, name)
            : await _operations.CreateFileAsync(folder, name);
        await AfterOperationAsync(result, isFolder ? "Couldn’t create the folder" : "Couldn’t create the file", result.AffectedPaths);

        // Offer to name it straight away, as Explorer does.
        if (result.Succeeded && result.AffectedPaths is [var created]
            && _allItems.FirstOrDefault(i => string.Equals(i.Model.FullPath, created, StringComparison.OrdinalIgnoreCase)) is { } item)
        {
            RenameRequested?.Invoke(this, item);
        }
    }

    public void RequestRename(FileItemViewModel? item)
    {
        if (item is not null && IsOperable(item))
        {
            RenameRequested?.Invoke(this, item);
        }
    }

    /// <summary>Asks the view to delete the selection through its guarded flow (Recycle Bin unless <paramref name="permanent"/>).</summary>
    public void RequestDelete(bool permanent)
    {
        if (SelectedPaths.Count > 0)
        {
            DeleteRequested?.Invoke(this, permanent);
        }
    }

    public void RequestBatchRename()
    {
        if (SelectedPathsInViewOrder.Count > 0)
        {
            BatchRenameRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RequestSelectAll()
    {
        if (IsItemsPage && Items.Count > 0)
        {
            SelectAllRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RequestFocusItems() => FocusItemsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Number of selected real files and folders (what copy, cut, rename and delete act on).</summary>
    public int OperableSelectionCount => _selection.Count(IsOperable);

    /// <summary>Opens the selection: the first folder navigates here; files open with their apps (at most 20 at once).</summary>
    public void OpenSelection()
    {
        if (_selection.FirstOrDefault(i => i.Model.Target is not null) is { } container)
        {
            Open(container);
            return;
        }

        foreach (var file in _selection.Where(i => i.Model.Kind == FileItemKind.File && !i.IsSample).Take(20))
        {
            Open(file);
        }
    }

    /// <summary>Copies the full paths of the selection (one per line) to the clipboard as text.</summary>
    public bool CopySelectedPathsToClipboard()
    {
        var paths = _selection.Where(i => !i.IsSample && !string.IsNullOrEmpty(i.Model.FullPath)).Select(i => i.Model.FullPath).ToList();
        if (paths.Count == 0 && CurrentLocation.IsPhysical && CurrentLocation.Path is { } here)
        {
            paths.Add(here);
        }

        if (paths.Count == 0)
        {
            return false;
        }

        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(string.Join(Environment.NewLine, paths));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        _notifications.Show(paths.Count == 1 ? "Path copied" : $"{paths.Count:N0} paths copied", paths.Count == 1 ? paths[0] : "One path per line.", NotificationSeverity.Success);
        return true;
    }

    /// <summary>Reports the outcome and reloads right away (not waiting for the watcher), selecting new items.</summary>
    /// <summary>Paths of the selected real items in the order they are shown (drives the batch rename counter).</summary>
    public IReadOnlyList<string> SelectedPathsInViewOrder =>
        Items.Where(i => _selection.Contains(i) && IsOperable(i)).Select(i => i.Model.FullPath).ToList();

    /// <summary>Reports a finished batch rename and reloads with the renamed items selected.</summary>
    public Task AfterBatchRenameAsync(BatchRenameResult result, IEnumerable<string> newPaths)
    {
        if (result.Renamed > 0)
        {
            _notifications.Show($"Renamed {Format.Count(result.Renamed, "item")}", "Use the same dialog again to change them back.", NotificationSeverity.Success);
        }

        var operation = new FileOperationResult(result.Error is null, result.Error);
        return AfterOperationAsync(operation, "Batch rename didn’t finish", result.Renamed > 0 ? newPaths : null);
    }

    private async Task AfterOperationAsync(FileOperationResult result, string failureTitle, IEnumerable<string>? select)
    {
        if (!result.Succeeded && !result.Cancelled)
        {
            _notifications.Show(failureTitle, result.Error ?? "Unknown error.", NotificationSeverity.Error);
        }

        // Search results are re-run too, so deleted or renamed files don't linger in the list.
        if (CurrentLocation.IsPhysical || IsSearchPage)
        {
            if (select is not null)
            {
                _pendingSelection = new HashSet<string>(select, StringComparer.OrdinalIgnoreCase);
            }

            await LoadAsync(CurrentLocation, preserveFilter: true, silent: true);
        }
    }

    // ----- Live updates ------------------------------------------------------------------

    private void Watch(Location location)
    {
        var path = location.Path!;
        if (_disposed || string.Equals(_watchedPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        StopWatching();
        try
        {
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size
                    | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                // Large buffer: copying many files at once can overflow the 8 KB default.
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += OnDiskChanged;
            watcher.Deleted += OnDiskChanged;
            watcher.Renamed += OnDiskChanged;
            watcher.Changed += OnDiskChanged;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _watchedPath = path;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Some locations (certain network shares, optical drives) cannot be watched. Manual refresh still works.
            _log.Warn($"Live updates unavailable for {path}.", ex);
        }
    }

    private void StopWatching()
    {
        _reloadTimer.Stop();
        if (_watcher is null)
        {
            return;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Created -= OnDiskChanged;
        _watcher.Deleted -= OnDiskChanged;
        _watcher.Renamed -= OnDiskChanged;
        _watcher.Changed -= OnDiskChanged;
        _watcher.Error -= OnWatcherError;
        _watcher.Dispose();
        _watcher = null;
        _watchedPath = null;
    }

    // Watcher events arrive on thread-pool threads; restart the debounce timer on the UI thread.
    private void OnDiskChanged(object sender, FileSystemEventArgs e) =>
        _dispatcher.TryEnqueue(() =>
        {
            if (!_disposed && ReferenceEquals(sender, _watcher))
            {
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        });

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        // Buffer overflow or the folder went away: a full reload resolves both.
        _log.Warn($"File watcher error for {_watchedPath}.", e.GetException());
        OnDiskChanged(sender, new FileSystemEventArgs(WatcherChangeTypes.All, _watchedPath ?? string.Empty, null));
    }

    private Task ReloadAfterDiskChangeAsync() =>
        _disposed || IsLoading || CurrentLocation.Path is null
            ? Task.CompletedTask
            : LoadAsync(CurrentLocation, preserveFilter: true, silent: true);

    /// <summary>Stops live updates. Called when the tab closes.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopWatching();
        _loadCts?.Cancel();
    }
}
