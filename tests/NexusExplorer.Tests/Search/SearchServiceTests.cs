using System.Diagnostics;
using NexusExplorer.Services.Search.Extraction;

namespace NexusExplorer.Tests.Search;

public sealed class SearchServiceTests : IDisposable
{
    private readonly TempFolder _files = new();
    private readonly TestLogger _log = new();

    public void Dispose() => _files.Dispose();

    private async Task<(List<FileItem> Items, SearchSummary Summary)> RunAsync(ISearchService service, SearchScope scope, string query, bool hidden = false)
    {
        var items = new List<FileItem>();
        var summary = await service.SearchAsync(new SearchRequest(scope, SearchQuery.Parse(query), hidden), batch =>
        {
            lock (items)
            {
                items.AddRange(batch);
            }
        }, CancellationToken.None);
        return (items, summary);
    }

    [Fact]
    public async Task Live_search_finds_names_and_content_in_documents()
    {
        _files.File(@"a\notes.txt", "Remember the PASSPHRASE meeting");
        TestDocuments.Docx(_files.Combine(@"b\minutes.docx"), "Discussed the passphrase rotation");
        TestDocuments.Pdf(_files.Combine(@"c\scan.pdf"), "nothing relevant");
        var service = new SearchService(new NavigationService(), _log);

        var (items, summary) = await RunAsync(service, SearchScope.ForFolder(_files.Path), "content:passphrase");
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.NotNull(i.Snippet));
        Assert.Equal(0, summary.IndexedFolders);
        Assert.Equal(1, summary.LiveFolders);
    }

    [Fact]
    public async Task Multiple_folders_are_searched_once_each()
    {
        _files.File(@"one\report.txt");
        _files.File(@"two\report.txt");
        _files.File(@"one\sub\report.txt");
        var service = new SearchService(new NavigationService(), _log);

        // "one\sub" is inside "one", so it is not searched twice.
        var scope = SearchScope.ForFolders([_files.Combine("one"), _files.Combine("two"), _files.Combine(@"one\sub")]);
        Assert.Equal(2, scope.Folders.Count);
        var (items, _) = await RunAsync(service, scope, "report");
        Assert.Equal(3, items.Count);
        Assert.Equal(3, items.Select(i => i.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Live_search_does_not_follow_junctions()
    {
        var outside = new TempFolder();
        try
        {
            File.WriteAllText(Path.Combine(outside.Path, "elsewhere.txt"), "x");
            var link = _files.Combine("link");
            var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside.Path}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            await mklink.WaitForExitAsync();

            var (items, _) = await RunAsync(new SearchService(new NavigationService(), _log), SearchScope.ForFolder(_files.Path), "elsewhere");
            Assert.Empty(items);
        }
        finally
        {
            if (Directory.Exists(_files.Combine("link")))
            {
                Directory.Delete(_files.Combine("link"));
            }

            outside.Dispose();
        }
    }

    [Fact]
    public async Task Indexed_folders_are_answered_from_the_index()
    {
        var data = new TempFolder();
        try
        {
            _files.File(@"docs\budget.txt", "travel budget for Kyoto");
            using var index = new SearchIndexService(data.Combine("index.db"), new ContentExtractor(), _log);
            index.Start(TimeSpan.Zero);
            await index.AddLocationAsync(_files.Path);
            var clock = Stopwatch.StartNew();
            while ((index.IsBusy || index.QueueLength > 0 || index.Roots.Any(r => r.LastScan is null)) && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(100);
            }

            var service = new SearchService(new NavigationService(), _log, index);
            var (items, summary) = await RunAsync(service, SearchScope.ForFolder(_files.Combine("docs")), "content:kyoto");
            Assert.Single(items);
            Assert.Equal(1, summary.IndexedFolders);
            Assert.Equal(0, summary.LiveFolders);

            var (all, _) = await RunAsync(service, SearchScope.Indexed, "budget");
            Assert.Single(all);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            data.Dispose();
        }
    }

    [Fact]
    public async Task Missing_scope_folders_are_reported()
    {
        var (items, summary) = await RunAsync(new SearchService(new NavigationService(), _log), SearchScope.ForFolder(_files.Combine("nope")), "x");
        Assert.Empty(items);
        Assert.Single(summary.MissingFolders!);
    }

    [Fact]
    public void Scope_encoding_round_trips()
    {
        var scope = SearchScope.ForFolders([@"C:\A", @"D:\"]);
        Assert.Equal(scope.Folders, SearchScope.Decode(scope.Encode()).Folders);
        Assert.True(SearchScope.Decode("index").AllIndexed);
        Assert.True(SearchScope.IsSameOrInside(@"D:\x\y", @"D:\"));
        Assert.False(SearchScope.IsSameOrInside(@"C:\AB", @"C:\A"));
    }
}
