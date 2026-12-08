using NexusExplorer.Services.Search;

namespace NexusExplorer.ViewModels;

/// <summary>Search commands for the Command Center: everywhere-search, saved searches, the search index.</summary>
public sealed partial class MainViewModel
{
    private ISearchIndexService _searchIndex = null!;
    private ISearchHistoryStore _searchHistory = null!;

    /// <summary>Raised when the search index settings should open.</summary>
    public event EventHandler? SearchIndexSettingsRequested;

    /// <summary>Raised when the search on screen should be saved (the window asks for a name).</summary>
    public event EventHandler? SaveSearchRequested;

    public ISearchHistoryStore SearchHistory => _searchHistory;

    public void OpenSearchIndexSettings() => SearchIndexSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void InitializeSearch(ISearchIndexService searchIndex, ISearchHistoryStore searchHistory)
    {
        _searchIndex = searchIndex;
        _searchHistory = searchHistory;

        // Saved searches appear as commands, so load them once now; later changes refresh the snapshot.
        _ = LoadSavedSearchesAsync();
    }

    private async Task LoadSavedSearchesAsync()
    {
        try
        {
            await _searchHistory.GetSavedAsync();
        }
        catch (Exception ex)
        {
            _log.Warn("Saved searches could not be loaded.", ex);
        }
    }

    private string? NeedsSearchPage() =>
        ActivePane is { IsSearchPage: true } pane && !string.IsNullOrWhiteSpace(pane.CurrentLocation.Query) ? null : "Run a search first.";

    private string? NeedsIndexedLocations() =>
        _searchIndex.Roots.Count > 0 ? null : "No locations are indexed yet. Use “Manage search index” to add some.";

    private string? NeedsUnindexedFolder()
    {
        if (ActivePane?.CurrentLocation is not { IsPhysical: true, Path: { } path })
        {
            return NeedFolder;
        }

        return _searchIndex.FindCoveringRoot(path, needContent: false) is null ? null : "This folder is already in the search index.";
    }

    private void RegisterSearchCommands(ICommandRegistry c)
    {
        const string search = CommandCategories.Search;

        c.Register(Cmd("search.everywhere", "Search everything indexed", search, Glyphs.Search,
            Sync(() => ActivePane?.SearchEverywhere()), "Searches every indexed folder and drive at once, using the words in the search box.",
            () => NeedsPane() ?? NeedsIndexedLocations(), keywords: ["all drives", "global", "everywhere", "index"]));
        c.Register(Cmd("search.save", "Save this search", search, "",
            Sync(() => SaveSearchRequested?.Invoke(this, EventArgs.Empty)), "Keeps the words, filters and location to run again later.",
            NeedsSearchPage, keywords: ["bookmark", "favorite search", "smart folder"]));
        c.Register(Cmd("search.clearfilters", "Clear search filters", search, "",
            Sync(() => ActivePane?.ClearSearchFilters()), "Keeps only the words searched for.",
            () => NeedsSearchPage() ?? (ActivePane!.HasSearchFilters ? null : "This search has no filters."), keywords: ["reset", "remove filters"]));
        c.Register(Cmd("search.index.manage", "Manage search index", search, "",
            Sync(OpenSearchIndexSettings), "Choose the folders and drives to index, see progress, pause or rebuild.",
            keywords: ["index", "indexing", "locations", "settings"]));
        c.Register(Cmd("search.index.addfolder", "Add this folder to the search index", search, "",
            AddActiveFolderToIndexAsync, "Indexes the folder on screen for instant search and search inside documents.",
            NeedsUnindexedFolder, keywords: ["index", "instant search"]));
        c.Register(Cmd("search.index.pause", "Pause search indexing", search, "",
            Sync(ToggleIndexPause), "Stops background indexing until you resume it. Searches still work.",
            state: () => _searchIndex.IsPaused ? "Paused" : "Running", keywords: ["index", "resume", "stop indexing"]));
        c.Register(Cmd("search.index.rebuild", "Rebuild search index", search, "",
            () => _searchIndex.RebuildAsync(), "Indexes every location again from scratch. Your files are not touched.",
            NeedsIndexedLocations, keywords: ["index", "reindex", "repair"]));
        c.Register(Cmd("search.history.clear", "Clear search history", search, "",
            ClearSearchHistoryAsync, "Forgets recent searches. Saved searches are kept.", keywords: ["history", "privacy", "forget"]));

        c.RegisterProvider(() => _searchHistory.SavedSnapshot.Select(saved => Cmd(
            $"search.saved.{saved.Id}", $"Run saved search: {saved.Name}", search, Glyphs.Search,
            Sync(() => ActivePane?.OpenSearch(saved.Query, saved.Scope)),
            $"{saved.Query}  ·  {SearchScope.Decode(saved.Scope).Describe()}", NeedsPane, keywords: ["saved search", "smart folder"])));
        c.RegisterProvider(() => _searchHistory.SavedSnapshot.Select(saved => Cmd(
            $"search.saved.delete.{saved.Id}", $"Delete saved search: {saved.Name}", search, "",
            () => _searchHistory.DeleteSavedAsync(saved.Id), "Removes the saved search only; no files are touched.",
            destructive: true, keywords: ["saved search", "remove"])));
    }

    private void ToggleIndexPause()
    {
        if (_searchIndex.IsPaused)
        {
            _searchIndex.Resume();
            _notifications.Show("Search indexing resumed", "The index catches up with changes in the background.", NotificationSeverity.Informational);
        }
        else
        {
            _searchIndex.Pause();
            _notifications.Show("Search indexing paused", "Searches still work; recent changes may be missing until you resume.", NotificationSeverity.Informational);
        }
    }

    private async Task AddActiveFolderToIndexAsync()
    {
        if (ActivePane?.CurrentLocation.Path is not { } path)
        {
            return;
        }

        var result = await _searchIndex.AddLocationAsync(path);
        _notifications.Show(result.Added ? "Added to the search index" : "Not added", result.Message,
            result.Added ? NotificationSeverity.Success : NotificationSeverity.Warning);
    }

    private async Task ClearSearchHistoryAsync()
    {
        await _searchHistory.ClearHistoryAsync();
        _notifications.Show("Search history cleared", "Saved searches were kept.", NotificationSeverity.Success);
    }
}
