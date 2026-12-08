using NexusExplorer.Services.Search;

namespace NexusExplorer.ViewModels;

/// <summary>
/// Search page: where it looks (scope), the filter chips, the source of the results, history and
/// saved searches. The query text stays the single source of truth: every chip rewrites it.
/// </summary>
public sealed partial class FileBrowserViewModel
{
    /// <summary>Filter keys each chip owns. Choosing a value removes every key of its group first.</summary>
    private static readonly Dictionary<string, string[]> FilterGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["type"] = ["kind", "ext", "type"],
        ["size"] = ["size"],
        ["modified"] = ["modified", "date", "changed", "datemodified"],
        ["created"] = ["created", "datecreated"],
        ["content"] = ["content", "contains", "text"],
        ["hidden"] = ["hidden"],
        ["attr"] = ["attr", "attrib", "attributes"],
        ["parent"] = ["in", "folder", "parent", "path"],
        ["drive"] = ["drive"],
    };

    private static readonly Dictionary<string, string> KindNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["folder"] = "Folders", ["folders"] = "Folders", ["file"] = "Files", ["files"] = "Files",
        ["image"] = "Images", ["video"] = "Videos", ["audio"] = "Audio", ["document"] = "Documents",
        ["spreadsheet"] = "Spreadsheets", ["presentation"] = "Presentations", ["pdf"] = "PDFs",
        ["archive"] = "Archives", ["code"] = "Code", ["text"] = "Text files", ["executable"] = "Apps", ["app"] = "Apps",
    };

    private static readonly Dictionary<string, string> DateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["today"] = "Today", ["yesterday"] = "Yesterday",
        ["thisweek"] = "This week", ["thismonth"] = "This month", ["thisyear"] = "This year",
        ["lastweek"] = "Last week", ["lastmonth"] = "Last month", ["lastyear"] = "Last year",
        ["week"] = "Past 7 days", ["7d"] = "Past 7 days", ["month"] = "Past 30 days", ["30d"] = "Past 30 days",
        ["year"] = "Past year", ["365d"] = "Past year",
    };

    private readonly ISearchHistoryStore _searchHistory;
    private readonly ISearchIndexService _searchIndex;

    /// <summary>Where the search on screen looks.</summary>
    public SearchScope CurrentSearchScope => SearchScope.Decode(CurrentLocation.Scope);

    public string SearchScopeLabel => IsSearchPage ? $"In: {CurrentSearchScope.Describe()}" : string.Empty;

    public string SearchTypeLabel => ChipLabel("Type", Lookup(KindNames, Filter("kind")) ?? Upper(Filter("ext", "type")));

    public string SearchSizeLabel => ChipLabel("Size", Upper(Filter("size")));

    public string SearchModifiedLabel => ChipLabel("Modified", Lookup(DateNames, Filter(FilterGroups["modified"])));

    public string SearchCreatedLabel => ChipLabel("Created", Lookup(DateNames, Filter(FilterGroups["created"])));

    public string SearchContentLabel => Filter(FilterGroups["content"]) is { Length: > 0 } text ? $"Contains “{text}”" : "Contains text";

    public string? SearchContentValue => Filter(FilterGroups["content"]);

    public string SearchHiddenLabel => Filter("hidden")?.ToLowerInvariant() switch
    {
        "yes" or "true" or "only" or "1" => "Hidden only",
        "no" or "false" or "none" or "0" => "No hidden items",
        _ => "Hidden items",
    };

    /// <summary>True when the query has any filter a chip could clear.</summary>
    public bool HasSearchFilters => IsSearchPage && SearchQuery.WithFilter(CurrentLocation.Query ?? string.Empty, AllFilterKeys, null)
        != SearchQuery.ToExplicitText(CurrentLocation.Query ?? string.Empty);

    /// <summary>How the search page got its results: "Index", "Live scan" or both.</summary>
    [ObservableProperty]
    public partial string? SearchSourceText { get; set; }

    /// <summary>How everyday words in the query were read ("PDFs modified this month").</summary>
    [ObservableProperty]
    public partial string? SearchInterpretationText { get; set; }

    /// <summary>Some scope folder is not in the search index yet, so offering to index it makes sense.</summary>
    [ObservableProperty]
    public partial bool CanIndexSearchScope { get; set; }

    private static IReadOnlyCollection<string> AllFilterKeys { get; } = [.. FilterGroups.Values.SelectMany(k => k)];

    partial void OnCurrentLocationChanged(Location value) => NotifySearchChips();

    private void NotifySearchChips()
    {
        OnPropertyChanged(nameof(CurrentSearchScope));
        OnPropertyChanged(nameof(SearchScopeLabel));
        OnPropertyChanged(nameof(SearchTypeLabel));
        OnPropertyChanged(nameof(SearchSizeLabel));
        OnPropertyChanged(nameof(SearchModifiedLabel));
        OnPropertyChanged(nameof(SearchCreatedLabel));
        OnPropertyChanged(nameof(SearchContentLabel));
        OnPropertyChanged(nameof(SearchContentValue));
        OnPropertyChanged(nameof(SearchHiddenLabel));
        OnPropertyChanged(nameof(HasSearchFilters));
        if (!IsSearchPage)
        {
            SearchSourceText = null;
            SearchInterpretationText = null;
            CanIndexSearchScope = false;
        }
    }

    /// <summary>
    /// Replaces the filter of one chip group (<c>type</c>, <c>size</c>, <c>modified</c>, <c>created</c>,
    /// <c>content</c>, <c>hidden</c>…) and runs the search again. An empty <paramref name="value"/> removes it.
    /// <paramref name="value"/> is a full token ("kind:pdf", "size:&gt;500mb") or, for text, the bare text.
    /// </summary>
    public void ApplySearchFilter(string group, string? value)
    {
        if (!IsSearchPage || !FilterGroups.TryGetValue(group, out var keys))
        {
            return;
        }

        string? replacement = null;
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            replacement = trimmed.Contains(':') && !group.Equals("content", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : $"{keys[0]}:{QuoteIfNeeded(trimmed)}";
        }

        OpenSearch(CurrentSearchScope, SearchQuery.WithFilter(CurrentLocation.Query ?? string.Empty, keys, replacement));
    }

    /// <summary>Drops every filter and keeps only the words searched for.</summary>
    public void ClearSearchFilters()
    {
        if (IsSearchPage)
        {
            OpenSearch(CurrentSearchScope, SearchQuery.WithFilter(CurrentLocation.Query ?? string.Empty, AllFilterKeys, null));
        }
    }

    /// <summary>Runs the search on screen again in another scope.</summary>
    public void SetSearchScope(SearchScope scope)
    {
        if (!scope.IsEmpty)
        {
            OpenSearch(scope, CurrentLocation.Query ?? string.Empty);
        }
    }

    /// <summary>Adds <paramref name="folder"/> (a folder or a drive root) to the folders the search on screen looks in.</summary>
    public void AddSearchFolder(string folder)
    {
        var current = CurrentSearchScope;
        IEnumerable<string> folders = current.AllIndexed ? _searchIndex.Roots.Select(r => r.Path) : current.Folders;
        SetSearchScope(SearchScope.ForFolders([.. folders, folder]));
    }

    /// <summary>Stops looking in one folder of a multi-folder search.</summary>
    public void RemoveSearchFolder(string folder)
    {
        var rest = CurrentSearchScope.Folders.Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rest.Count > 0)
        {
            SetSearchScope(SearchScope.ForFolders(rest));
        }
    }

    /// <summary>Searches every indexed location for <paramref name="text"/> (or the query on screen).</summary>
    public void SearchEverywhere(string? text = null)
    {
        var query = text ?? (IsSearchPage ? CurrentLocation.Query : SearchText) ?? string.Empty;
        if (_searchIndex.Roots.Count == 0)
        {
            _notifications.Show(
                "No locations are indexed yet",
                "Open Search index settings (Command Center: “Manage search index”) and add the folders or drives you want to search instantly.",
                NotificationSeverity.Informational);
            return;
        }

        OpenSearch(SearchScope.Indexed, query);
    }

    /// <summary>Adds the folders of the search on screen to the search index.</summary>
    public async Task IndexSearchScopeAsync()
    {
        var scope = CurrentSearchScope;
        if (scope.AllIndexed)
        {
            return;
        }

        var messages = new List<string>();
        foreach (var folder in scope.Folders)
        {
            if (_searchIndex.FindCoveringRoot(folder, needContent: false) is not null)
            {
                continue;
            }

            var result = await _searchIndex.AddLocationAsync(folder);
            messages.Add(result.Message);
        }

        CanIndexSearchScope = false;
        if (messages.Count > 0)
        {
            _notifications.Show("Search index", string.Join(" ", messages), NotificationSeverity.Informational);
        }
    }

    /// <summary>Keeps the search on screen (query and scope) under <paramref name="name"/>.</summary>
    public async Task<bool> SaveSearchAsync(string name)
    {
        if (!IsSearchPage || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(CurrentLocation.Query))
        {
            return false;
        }

        try
        {
            await _searchHistory.SaveAsync(name.Trim(), CurrentLocation.Query, CurrentSearchScope.Encode());
            _notifications.Show("Search saved", $"“{name.Trim()}” is in the Command Center and the search box suggestions.", NotificationSeverity.Success);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Saving a search failed.", ex);
            _notifications.Show("Couldn’t save the search", ex.Message, NotificationSeverity.Error);
            return false;
        }
    }

    /// <summary>Opens a search with <paramref name="query"/> in <paramref name="scope"/>, and records it in the search history.</summary>
    public void OpenSearch(SearchScope scope, string query)
    {
        var text = query.Trim();
        if (scope.IsEmpty)
        {
            return;
        }

        if (text.Length > 0 && _settings.Current.KeepSearchHistory)
        {
            _ = RecordSearchAsync(text, scope.Encode());
        }

        _ = NavigateAsync(_navigation.Search(scope, text));
    }

    /// <summary>Opens a saved or recent search (scope as stored, see <see cref="SearchScope.Encode"/>).</summary>
    public void OpenSearch(string query, string encodedScope)
    {
        var scope = SearchScope.Decode(encodedScope);
        if (scope.IsEmpty)
        {
            _notifications.Show("Search location is gone", "That search looked in folders that no longer exist, so it runs in the current folder instead.", NotificationSeverity.Warning);
            SearchHere(query);
            return;
        }

        OpenSearch(scope, query);
    }

    private async Task RecordSearchAsync(string query, string scope)
    {
        try
        {
            await _searchHistory.RecordAsync(query, scope);
        }
        catch (Exception ex)
        {
            _log.Warn($"Couldn’t record the search in history: {ex.Message}");
        }
    }

    /// <summary>Status line pieces after a search finishes.</summary>
    private string DescribeSearchSummary(SearchSummary summary, SearchQuery query)
    {
        var parts = new List<string>
        {
            summary.IndexedFolders > 0 && summary.LiveFolders == 0
                ? $"{Format.Count(summary.Matches, "result")} from the index"
                : $"{Format.Count(summary.Matches, "result")} in {Format.Count(summary.FoldersScanned, "folder")}",
            $"{summary.Elapsed.TotalSeconds:0.0} s",
        };

        if (summary.HitLimit)
        {
            parts.Add($"stopped at {_search.MaxResults:N0}, narrow the search to see the rest");
        }

        if (query.Content is not null && summary.ContentPending > 0)
        {
            parts.Add($"{summary.ContentPending:N0} file{(summary.ContentPending == 1 ? string.Empty : "s")} not read by the index yet, so text matches may be missing");
        }

        if (summary.MissingFolders is { Count: > 0 } missing)
        {
            parts.Add($"not available right now: {string.Join(", ", missing.Select(SearchScope.DisplayName))}");
        }

        SearchSourceText = (summary.IndexedFolders, summary.LiveFolders) switch
        {
            ( > 0, 0) => "From the index",
            ( > 0, > 0) => "Index + live scan",
            (0, > 0) => "Live scan",
            _ => null,
        };

        return string.Join("  ·  ", parts);
    }

    private void UpdateIndexOffer(SearchScope scope) =>
        CanIndexSearchScope = !scope.AllIndexed && scope.Folders.Any(f => _searchIndex.FindCoveringRoot(f, needContent: false) is null);

    private string? Filter(params string[] keys) => IsSearchPage ? SearchQuery.FilterValue(CurrentLocation.Query ?? string.Empty, keys) : null;

    private static string ChipLabel(string name, string? value) => value is { Length: > 0 } ? $"{name}: {value}" : name;

    private static string? Lookup(Dictionary<string, string> names, string? value) =>
        value is null ? null : names.TryGetValue(value, out var name) ? name : value;

    private static string? Upper(string? value) => value?.ToUpperInvariant();

    private static string QuoteIfNeeded(string text)
    {
        var clean = text.Replace("\"", string.Empty, StringComparison.Ordinal);
        return clean.Any(char.IsWhiteSpace) ? $"\"{clean}\"" : clean;
    }
}
