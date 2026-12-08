using System.Diagnostics;
using NexusExplorer.Services.Search.Extraction;

namespace NexusExplorer.Tests.Search;

public sealed class SearchIndexTests : IDisposable
{
    private readonly TempFolder _data = new();   // index.db lives here
    private readonly TempFolder _files = new();  // the indexed location
    private readonly TestLogger _log = new();
    private readonly SearchIndexService _index;

    public SearchIndexTests()
    {
        _index = new SearchIndexService(_data.Combine("index.db"), new ContentExtractor(), _log, new TestSettings());
        _index.Start(TimeSpan.Zero);
    }

    public void Dispose()
    {
        _index.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _data.Dispose();
        _files.Dispose();
    }

    private async Task WaitIdleAsync(int timeoutSeconds = 30)
    {
        var clock = Stopwatch.StartNew();
        // Give the watcher debounce (4 s) a chance to queue work, then wait for the queue to drain.
        while (clock.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
        {
            await Task.Delay(150);
            if (!_index.IsBusy && _index.QueueLength == 0 && _index.Roots.All(r => r.State is not IndexRootState.Pending and not IndexRootState.Scanning))
            {
                return;
            }
        }

        throw new TimeoutException("Indexer did not finish. Log:\n" + string.Join('\n', _log.Lines));
    }

    private List<IndexHit> Query(string text, IReadOnlyList<string>? scopes = null, bool hidden = false) =>
        [.. _index.Query(SearchQuery.Parse(text), [.. _index.Roots.Select(r => r.Id)], scopes, hidden, CancellationToken.None)
            .Where(h => SearchQuery.Parse(text).Matches(new SearchEntry(h.Name, h.Parent, h.IsFolder, h.IsFolder ? null : h.Size,
                h.ModifiedUtc.ToLocalTime(), h.CreatedUtc.ToLocalTime(), h.Attributes)))];

    [Fact]
    public async Task Indexes_names_metadata_and_document_text()
    {
        _files.File(@"Projects\readme.txt", "The launch code is ORANGE-42");
        TestDocuments.Docx(_files.Combine(@"Projects\plan.docx"), "Budget for the Lisbon trip");
        TestDocuments.Pdf(_files.Combine(@"Archive\manual.pdf"), "Torque settings for the bicycle");
        _files.Sized(@"Media\clip.mp4", 3 * 1024 * 1024);

        var added = await _index.AddLocationAsync(_files.Path);
        Assert.True(added.Added, added.Message);
        await WaitIdleAsync();

        var root = Assert.Single(_index.Roots);
        Assert.Equal(IndexRootState.Ready, root.State);
        Assert.NotNull(root.LastScan);

        Assert.Single(Query("readme"));
        Assert.Single(Query("content:orange-42"));
        Assert.Single(Query("content:lisbon"));
        Assert.Single(Query("content:torque"));
        Assert.Single(Query("content:bicyc")); // prefix of the last word
        Assert.Single(Query("kind:video >1MB"));
        Assert.Empty(Query("content:nonexistentword"));

        var hit = Assert.Single(Query("content:lisbon"));
        Assert.Contains("Lisbon", hit.Snippet);

        // Scope limits results to a folder inside the indexed location.
        Assert.Single(Query("kind:pdf", [_files.Combine("Archive")]));
        Assert.Empty(Query("kind:pdf", [_files.Combine("Projects")]));
    }

    [Fact]
    public async Task Picks_up_changes_incrementally()
    {
        var keep = _files.File(@"a\keep.txt", "alpha");
        var gone = _files.File(@"a\gone.txt", "beta");
        _files.File(@"a\deep\deeper\obsolete.txt", "gamma");
        await _index.AddLocationAsync(_files.Path);
        await WaitIdleAsync();
        Assert.Single(Query("gone"));

        File.Delete(gone);
        File.WriteAllText(keep, "delta changed text");
        Directory.Delete(_files.Combine(@"a\deep"), recursive: true);
        _files.File(@"b\new folder\fresh.txt", "epsilon");

        // Watcher notices; a refresh also works if notifications are lost.
        _index.Refresh();
        await WaitIdleAsync();

        Assert.Empty(Query("gone"));
        Assert.Empty(Query("obsolete"));
        Assert.Empty(Query("deeper"));
        Assert.Single(Query("fresh"));
        Assert.Single(Query("content:delta"));
        Assert.Empty(Query("content:alpha")); // stale text was dropped
    }

    [Fact]
    public async Task Never_follows_junctions()
    {
        var outside = new TempFolder();
        try
        {
            File.WriteAllText(Path.Combine(outside.Path, "outside-secret.txt"), "x");
            var link = _files.Combine("link");
            var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside.Path}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            await mklink.WaitForExitAsync();
            Assert.True(Directory.Exists(link), "junction could not be created");

            await _index.AddLocationAsync(_files.Path);
            await WaitIdleAsync();

            Assert.Single(Query("link")); // the link itself is listed
            Assert.Empty(Query("outside-secret")); // but not followed
        }
        finally
        {
            if (Directory.Exists(_files.Combine("link")))
            {
                Directory.Delete(_files.Combine("link")); // removes the junction only
            }

            outside.Dispose();
        }
    }

    [Fact]
    public async Task Skips_excluded_folders_and_hidden_items_unless_asked()
    {
        _files.File(@"node_modules\pkg\index.js", "x");
        _files.File(@".git\config", "x");
        var hidden = _files.File(@"secret.txt", "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        await _index.AddLocationAsync(_files.Path);
        await WaitIdleAsync();

        Assert.Empty(Query("index"));
        Assert.Empty(Query("config"));
        Assert.Empty(Query("secret"));
        Assert.Single(Query("secret", hidden: true));
    }

    [Fact]
    public async Task Refuses_system_folders_and_nested_duplicates()
    {
        var windows = await _index.AddLocationAsync(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Assert.False(windows.Added);

        var missing = await _index.AddLocationAsync(_files.Combine("does-not-exist"));
        Assert.False(missing.Added);

        _files.Folder("inner");
        Assert.True((await _index.AddLocationAsync(_files.Combine("inner"))).Added);
        var parent = await _index.AddLocationAsync(_files.Path);
        Assert.True(parent.Added); // parent replaces the inner location
        Assert.Single(_index.Roots);

        var nested = await _index.AddLocationAsync(_files.Combine("inner"));
        Assert.False(nested.Added);
        await WaitIdleAsync();
    }

    [Fact]
    public async Task Removing_a_location_forgets_entries_but_keeps_files()
    {
        var file = _files.File("kept.txt", "hello");
        await _index.AddLocationAsync(_files.Path);
        await WaitIdleAsync();
        Assert.Single(Query("kept"));

        await _index.RemoveLocationAsync(_index.Roots[0].Id);
        Assert.Empty(_index.Roots);
        Assert.True(File.Exists(file));
        Assert.Empty(_index.Query(SearchQuery.Parse("kept"), [1, 2, 3], null, false, CancellationToken.None));
    }

    [Fact]
    public async Task Missing_location_is_marked_unavailable_and_keeps_entries()
    {
        var sub = _files.Folder("usb");
        _files.File(@"usb\photo.jpg", "x");
        await _index.AddLocationAsync(sub);
        await WaitIdleAsync();
        Assert.Single(Query("photo"));

        // Simulate an unplugged drive: the folder disappears.
        var moved = _files.Combine("usb-away");
        Directory.Move(sub, moved);
        _index.Refresh();
        await WaitIdleAsync();

        var root = Assert.Single(_index.Roots);
        Assert.Equal(IndexRootState.Unavailable, root.State);
        Assert.False(root.IsQueryable);
        Assert.Single(Query("photo")); // entries kept for when the drive returns
    }

    [Fact]
    public async Task Pause_stops_work_until_resumed()
    {
        for (var i = 0; i < 50; i++)
        {
            _files.File($@"many\file{i}.txt", $"text {i}");
        }

        _index.Pause();
        await _index.AddLocationAsync(_files.Path);
        await Task.Delay(500);
        Assert.True(_index.IsPaused);
        Assert.Null(_index.Roots[0].LastScan);

        _index.Resume();
        await WaitIdleAsync();
        Assert.NotNull(_index.Roots[0].LastScan);
        Assert.Equal(50, Query("file").Count);
    }
}
