namespace NexusExplorer.ViewModels;

/// <summary>
/// State and behavior of one browser tab: current location, history, items, view mode,
/// sorting, filtering and selection.
/// </summary>
public sealed partial class FileBrowserViewModel : ObservableObject
{
    private readonly IFileSystemService _fileSystem;
    private readonly INavigationService _navigation;
    private readonly IMetadataStore _store;
    private readonly INotificationService _notifications;
    private readonly IAppLogger _log;
    private readonly NavigationHistory _history = new();

    private List<FileItemViewModel> _allItems = [];
    private List<FileItemViewModel> _selection = [];
    private CancellationTokenSource? _loadCts;

    public FileBrowserViewModel(
        IFileSystemService fileSystem,
        INavigationService navigation,
        IMetadataStore store,
        INotificationService notifications,
        ISettingsService settings,
        IAppLogger log)
    {
        _fileSystem = fileSystem;
        _navigation = navigation;
        _store = store;
        _notifications = notifications;
        _log = log;
        CurrentLocation = navigation.Home;
        ViewMode = settings.Current.DefaultViewMode;
        SortField = SortField.Name;
        SearchText = string.Empty;
    }

    /// <summary>Raised after a navigation completes (UI thread).</summary>
    public event EventHandler<Location>? Navigated;

    /// <summary>Raised when the selected items change.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when the user asks to open a location in a new tab.</summary>
    public event EventHandler<Location>? OpenInNewTabRequested;

    public ObservableCollection<FileItemViewModel> Items { get; } = [];
    public ObservableCollection<Location> Breadcrumb { get; } = [];
    public IReadOnlyList<FileItemViewModel> SelectedItems => _selection;
    public IReadOnlyList<FileItemViewModel> AllItems => _allItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Glyph), nameof(LocationPath), nameof(IsHome), nameof(IsBrowsing), nameof(IsLivePage), nameof(DateColumnHeader))]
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

    public string Title => CurrentLocation.Title;
    public string Glyph => CurrentLocation.Glyph;
    public string LocationPath => CurrentLocation.Path ?? CurrentLocation.Title;
    public bool IsHome => CurrentLocation.Kind == LocationKind.Home;
    public bool IsBrowsing => !IsHome;

    /// <summary>True for pages built from real data (This PC, Recent, Favorites).</summary>
    public bool IsLivePage => CurrentLocation.IsVirtual && !IsHome;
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

    /// <summary>Opens an item: containers navigate, files explain that they are sample data.</summary>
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
        else if (item.IsSample)
        {
            _notifications.ShowComingLater(FeatureCatalog.OpenFiles);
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

    private async Task LoadAsync(Location location, bool preserveFilter = false)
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
        ErrorMessage = null;
        IsLoading = true;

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

            _allItems = items.Select(i => new FileItemViewModel(i)).ToList();
            IsSampleData = sample;
            UpdateSelection([]);
            ApplyView();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _log.Error($"Failed to load {location.Key}.", ex);
            ErrorMessage = $"“{location.Title}” could not be opened. {ex.Message}";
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

        Navigated?.Invoke(this, location);
    }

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
        if (!CurrentLocation.IsVirtual)
        {
            query = Sort(query);
        }

        Items.Clear();
        foreach (var item in query)
        {
            Items.Add(item);
        }

        IsEmpty = Items.Count == 0 && !IsHome;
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
}
