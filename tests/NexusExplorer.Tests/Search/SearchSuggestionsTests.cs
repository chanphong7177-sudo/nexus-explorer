namespace NexusExplorer.Tests.Search;

public sealed class SearchSuggestionsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;

    private static readonly SearchHistoryEntry[] History =
    [
        new("budget 2026", @"C:\Work", 3, Now),
        new("kind:pdf invoice", "index", 1, Now),
        new("photos", @"D:\Media", 1, Now),
    ];

    private static readonly SavedSearch[] Saved =
    [
        new(1, "Big videos", "kind:video size:>1gb", "index", Now),
    ];

    [Fact]
    public void Empty_box_shows_saved_then_recent()
    {
        var list = SearchSuggestions.Build(string.Empty, History, Saved);
        Assert.Equal(SearchSuggestionKind.Saved, list[0].Kind);
        Assert.Equal(4, list.Count);
        Assert.All(list.Skip(1), s => Assert.Equal(SearchSuggestionKind.Recent, s.Kind));
        Assert.Equal("index", list[0].Scope);
    }

    [Fact]
    public void Typing_filters_by_name_and_query()
    {
        var list = SearchSuggestions.Build("invoice", History, Saved);
        var only = Assert.Single(list);
        Assert.Equal("kind:pdf invoice", only.Query);

        Assert.Equal("Big videos", Assert.Single(SearchSuggestions.Build("big", History, Saved)).Title);
    }

    [Fact]
    public void Partial_filter_keyword_is_completed_in_place()
    {
        var list = SearchSuggestions.Build("report si", [], []);
        var filter = Assert.Single(list);
        Assert.Equal(SearchSuggestionKind.Filter, filter.Kind);
        Assert.Equal("report size:", filter.Query);
        Assert.Null(filter.Scope);

        // A finished key:value or a single letter is not completed.
        Assert.Empty(SearchSuggestions.Build("size:>1gb", [], []));
        Assert.Empty(SearchSuggestions.Build("s", [], []));
    }

    [Fact]
    public void The_text_already_typed_is_not_suggested_back_and_limit_holds()
    {
        Assert.DoesNotContain(SearchSuggestions.Build("photos", History, Saved), s => s.Query == "photos");

        var many = Enumerable.Range(0, 30).Select(i => new SearchHistoryEntry($"query {i}", "index", 1, Now)).ToList();
        Assert.Equal(10, SearchSuggestions.Build(string.Empty, many, []).Count);
    }
}
