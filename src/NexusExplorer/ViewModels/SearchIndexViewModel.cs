using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using NexusExplorer.Services.Search;

namespace NexusExplorer.ViewModels;

/// <summary>One indexed location in the search index settings.</summary>
public sealed class IndexLocationViewModel(IndexedRoot root)
{
    public IndexedRoot Root { get; } = root;

    public string Path => Root.Path;

    public string Title => SearchScope.DisplayName(Root.Path);

    public string Glyph => Root.State switch
    {
        IndexRootState.Ready => "",
        IndexRootState.Unavailable => "",
        IndexRootState.Error => "",
        _ => "",
    };

    public string StateText => Root.State switch
    {
        IndexRootState.Pending => "Waiting for the first scan",
        IndexRootState.Scanning => "Scanning now",
        IndexRootState.Ready => Root.LastScan is { } last
            ? $"Up to date · last full scan {last.ToLocalTime():g}{(Root.LastScanDuration is { } took ? $" ({took.TotalSeconds:0} s)" : string.Empty)}"
            : "Ready",
        IndexRootState.Unavailable => "Not reachable right now (drive unplugged or offline). Its entries are kept and come back when it does.",
        IndexRootState.Error => $"Problem: {Root.Error ?? "unknown error"}",
        _ => string.Empty,
    };

    public string CountsText
    {
        get
        {
            var text = $"{Root.EntryCount:N0} items";
            if (!Root.IncludeContent)
            {
                return text + " · names only";
            }

            text += $" · text read from {Root.ContentIndexed:N0} files";
            return Root.ContentPending > 0 ? text + $" · {Root.ContentPending:N0} waiting" : text;
        }
    }
}

/// <summary>
/// Search index settings: which locations are indexed, what the indexer is doing, pause/rebuild,
/// and the search history switch. Everything stays on this PC.
/// </summary>
public sealed partial class SearchIndexViewModel : ObservableObject, IDisposable
{
    private readonly ISearchIndexService _index;
    private readonly ISearchHistoryStore _history;
    private readonly ISettingsService _settings;
    private readonly INotificationService _notifications;
    private readonly DispatcherQueue _dispatcher;
    private bool _refreshQueued;

    public SearchIndexViewModel(ISearchIndexService index, ISearchHistoryStore history, ISettingsService settings, INotificationService notifications)
    {
        _index = index;
        _history = history;
        _settings = settings;
        _notifications = notifications;
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Create the search index settings on the UI thread.");
        StatusText = index.Status.Describe();
        SizeText = string.Empty;
        IsPaused = index.IsPaused;
        _index.StatusChanged += OnIndexChanged;
        _index.RootsChanged += OnIndexChanged;
    }

    public ObservableCollection<IndexLocationViewModel> Locations { get; } = [];

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string SizeText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseText))]
    public partial bool IsPaused { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public string PauseText => IsPaused ? "Resume indexing" : "Pause indexing";

    public bool KeepHistory
    {
        get => _settings.Current.KeepSearchHistory;
        set
        {
            if (_settings.Current.KeepSearchHistory != value)
            {
                _settings.Current.KeepSearchHistory = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }

    public async Task RefreshAsync()
    {
        var roots = await _index.GetRootsWithCountsAsync();
        Locations.Clear();
        foreach (var root in roots)
        {
            Locations.Add(new IndexLocationViewModel(root));
        }

        IsEmpty = Locations.Count == 0;
        StatusText = _index.Status.Describe();
        IsPaused = _index.IsPaused;
        SizeText = $"Index size on disk: {Format.Bytes(_index.IndexSizeBytes)} · stored only on this PC";
    }

    /// <summary>Adds a folder or drive. Returns the message to show (why it was refused, or what happens next).</summary>
    public async Task AddAsync(string path, bool includeContent)
    {
        var result = await _index.AddLocationAsync(path, includeContent);
        _notifications.Show(result.Added ? "Location added to the search index" : "Not added", result.Message,
            result.Added ? NotificationSeverity.Success : NotificationSeverity.Warning);
        await RefreshAsync();
    }

    public async Task RemoveAsync(IndexLocationViewModel location)
    {
        await _index.RemoveLocationAsync(location.Root.Id);
        await RefreshAsync();
    }

    public async Task RebuildAsync(IndexLocationViewModel? location = null)
    {
        await _index.RebuildAsync(location?.Root.Id);
        await RefreshAsync();
    }

    public void RescanNow(IndexLocationViewModel? location = null) => _index.Refresh(location?.Root.Id);

    [RelayCommand]
    private void TogglePause()
    {
        if (_index.IsPaused)
        {
            _index.Resume();
        }
        else
        {
            _index.Pause();
        }

        IsPaused = _index.IsPaused;
        StatusText = _index.Status.Describe();
    }

    public async Task ClearHistoryAsync()
    {
        await _history.ClearHistoryAsync();
        _notifications.Show("Search history cleared", "Saved searches were kept.", NotificationSeverity.Success);
    }

    // Index events arrive on the indexer thread, often many per second while scanning. Coalesce them
    // into one refresh at a time on the UI thread.
    private void OnIndexChanged(object? sender, EventArgs e)
    {
        if (_refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        _dispatcher.TryEnqueue(async () =>
        {
            await Task.Delay(1000);
            _refreshQueued = false;
            await RefreshAsync();
        });
    }

    public void Dispose()
    {
        _index.StatusChanged -= OnIndexChanged;
        _index.RootsChanged -= OnIndexChanged;
    }
}
