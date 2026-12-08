namespace NexusExplorer.Services.Search;

public enum SearchSuggestionKind
{
    Saved,
    Recent,
    Filter,
}

/// <summary>One entry in the search box drop-down.</summary>
/// <param name="Query">Text the search box gets when this entry is chosen.</param>
/// <param name="Scope">Encoded scope of a saved or recent search (see <see cref="SearchScope.Encode"/>); null for filter hints.</param>
public sealed record SearchSuggestion(SearchSuggestionKind Kind, string Title, string Detail, string Query, string? Scope)
{
    public string Glyph => Kind switch
    {
        SearchSuggestionKind.Saved => "",
        SearchSuggestionKind.Recent => "",
        _ => "",
    };

    /// <summary>The search box shows this when the entry is highlighted.</summary>
    public override string ToString() => Query;
}

/// <summary>Builds search box suggestions from saved searches, recent searches and the filter keywords.</summary>
public static class SearchSuggestions
{
    public static IReadOnlyList<(string Key, string Hint)> FilterKeys { get; } =
    [
        ("kind:", "Type: image, video, audio, document, pdf, spreadsheet, archive, code, folder"),
        ("ext:", "File extension, for example ext:docx or ext:jpg,png"),
        ("size:", "Size, for example size:>100mb, size:<1kb or size:1mb..10mb"),
        ("modified:", "today, yesterday, thisweek, lastmonth, thisyear or 2026-01-01..2026-03-31"),
        ("created:", "When the file was created, same values as modified:"),
        ("content:", "Text inside documents, for example content:\"invoice 2026\""),
        ("in:", "Name of a parent folder, for example in:reports"),
        ("drive:", "Only one drive, for example drive:D"),
        ("hidden:", "hidden:yes for hidden items only, hidden:no to leave them out"),
        ("attr:", "Attributes: readonly, hidden, system, archive, compressed, encrypted (-name excludes)"),
        ("name:", "Name contains this text"),
    ];

    public static IReadOnlyList<SearchSuggestion> Build(
        string text,
        IReadOnlyList<SearchHistoryEntry> history,
        IReadOnlyList<SavedSearch> saved,
        int max = 10)
    {
        var result = new List<SearchSuggestion>();
        var trimmed = text.Trim();

        // Filter keyword completion for the word being typed ("si" → "size:").
        var lastSpace = text.LastIndexOf(' ');
        var lastWord = text[(lastSpace + 1)..];
        if (lastWord.Length >= 2 && !lastWord.Contains(':') && !lastWord.Contains('"'))
        {
            var prefix = text[..(lastSpace + 1)];
            result.AddRange(FilterKeys
                .Where(f => f.Key.StartsWith(lastWord, StringComparison.OrdinalIgnoreCase))
                .Take(3)
                .Select(f => new SearchSuggestion(SearchSuggestionKind.Filter, f.Key, f.Hint, prefix + f.Key, null)));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in saved)
        {
            if (trimmed.Length == 0 || s.Name.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase) || s.Query.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))
            {
                seen.Add(s.Query + "\n" + s.Scope);
                result.Add(new SearchSuggestion(SearchSuggestionKind.Saved, s.Name, $"{s.Query}  ·  {SearchScope.Decode(s.Scope).Describe()}", s.Query, s.Scope));
            }
        }

        foreach (var h in history)
        {
            if (result.Count >= max)
            {
                break;
            }

            // The exact text typed is not worth suggesting back.
            if ((trimmed.Length == 0 || h.Query.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase))
                && !h.Query.Equals(trimmed, StringComparison.CurrentCultureIgnoreCase)
                && seen.Add(h.Query + "\n" + h.Scope))
            {
                result.Add(new SearchSuggestion(SearchSuggestionKind.Recent, h.Query, SearchScope.Decode(h.Scope).Describe(), h.Query, h.Scope));
            }
        }

        return result.Count > max ? result.Take(max).ToList() : result;
    }
}
