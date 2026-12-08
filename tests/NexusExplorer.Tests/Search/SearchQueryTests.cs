namespace NexusExplorer.Tests.Search;

public sealed class SearchQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 15, 30, 0); // a Tuesday

    private static bool Matches(SearchQuery q, string name, string parent = @"C:\Data", bool folder = false, long? size = 100,
        DateTime? modified = null, DateTime? created = null, FileAttributes attributes = FileAttributes.Normal) =>
        q.Matches(new SearchEntry(name, parent, folder, folder ? null : size, modified ?? Now, created ?? Now, attributes));

    [Fact]
    public void Plain_words_must_all_appear_in_the_name()
    {
        var q = SearchQuery.Parse("tax report", Now);
        Assert.True(Matches(q, "2025 Tax Report.pdf"));
        Assert.False(Matches(q, "tax.pdf"));
    }

    [Fact]
    public void Wildcards_match_the_whole_name()
    {
        var q = SearchQuery.Parse("IMG_*.jpg", Now);
        Assert.True(Matches(q, "IMG_0042.jpg"));
        Assert.False(Matches(q, "old IMG_0042.jpg"));
    }

    [Fact]
    public void Extension_and_kind_filters()
    {
        Assert.True(Matches(SearchQuery.Parse("ext:pdf", Now), "a.PDF"));
        Assert.False(Matches(SearchQuery.Parse("*.pdf", Now), "a.docx"));
        Assert.True(Matches(SearchQuery.Parse("kind:image", Now), "photo.jpeg"));
        Assert.False(Matches(SearchQuery.Parse("kind:image", Now), "photo.mp4"));
        Assert.True(Matches(SearchQuery.Parse("kind:folder", Now), "Invoices", folder: true));
        Assert.False(Matches(SearchQuery.Parse("kind:folder", Now), "Invoices.txt"));
    }

    [Fact]
    public void Bare_size_comparison_is_a_size_filter()
    {
        var q = SearchQuery.Parse(">500MB", Now);
        Assert.Equal(500L * 1024 * 1024 + 1, q.MinSize);
        Assert.Empty(q.NamePatterns);
        Assert.True(Matches(q, "movie.mkv", size: 600L * 1024 * 1024));
        Assert.False(Matches(q, "movie.mkv", size: 400L * 1024 * 1024));
        Assert.False(Matches(q, "folder", folder: true)); // size filters skip folders
    }

    [Fact]
    public void Size_ranges_and_empty()
    {
        var range = SearchQuery.Parse("size:1MB..2MB", Now);
        Assert.True(Matches(range, "a.bin", size: 1_500_000));
        Assert.False(Matches(range, "a.bin", size: 3_000_000));
        Assert.True(Matches(SearchQuery.Parse("size:empty", Now), "zero.txt", size: 0));
    }

    [Fact]
    public void Natural_phrase_PDFs_this_month()
    {
        var q = SearchQuery.Parse("PDFs this month", Now);
        Assert.NotNull(q.Interpretation);
        Assert.Contains(FileCategory.Pdf, q.Categories);
        Assert.Equal(new DateTime(2026, 12, 1), q.ModifiedAfter);
        Assert.Empty(q.NamePatterns);
        Assert.True(Matches(q, "statement.pdf", modified: new DateTime(2026, 12, 3)));
        Assert.False(Matches(q, "statement.pdf", modified: new DateTime(2026, 11, 30)));
        Assert.False(Matches(q, "statement.docx", modified: new DateTime(2026, 12, 3)));
    }

    [Fact]
    public void Natural_phrase_with_size_and_created()
    {
        var videos = SearchQuery.Parse("videos larger than 1GB", Now);
        Assert.Contains(FileCategory.Video, videos.Categories);
        Assert.Equal(1L * 1024 * 1024 * 1024 + 1, videos.MinSize);

        var photos = SearchQuery.Parse("photos created last year", Now);
        Assert.Equal(new DateTime(2025, 1, 1), photos.CreatedAfter);
        Assert.Equal(new DateTime(2026, 1, 1), photos.CreatedBefore);
        Assert.Null(photos.ModifiedAfter);
    }

    [Fact]
    public void A_single_kind_word_stays_a_name_search()
    {
        var q = SearchQuery.Parse("photos", Now);
        Assert.Null(q.Interpretation);
        Assert.Single(q.NamePatterns);
        Assert.True(Matches(q, "Photos", folder: true));
    }

    [Fact]
    public void Quoted_words_are_never_reinterpreted()
    {
        var q = SearchQuery.Parse("\"pdfs this month\"", Now);
        Assert.Null(q.Interpretation);
        Assert.True(Matches(q, "pdfs this month.txt"));
    }

    [Fact]
    public void Natural_words_mix_with_explicit_filters()
    {
        var q = SearchQuery.Parse("PDFs this month size:>10MB", Now);
        Assert.NotNull(q.Interpretation);
        Assert.Contains(FileCategory.Pdf, q.Categories);
        Assert.Equal(10L * 1024 * 1024 + 1, q.MinSize);
        Assert.Empty(q.NamePatterns);
    }

    [Theory]
    [InlineData("today", "2026-12-08", null)]
    [InlineData("yesterday", "2026-12-07", "2026-12-08")]
    [InlineData("thismonth", "2026-12-01", null)]
    [InlineData("lastmonth", "2026-11-01", "2026-12-01")]
    [InlineData("thisyear", "2026-01-01", null)]
    [InlineData("2026-03-05", "2026-03-05", "2026-03-06")]
    [InlineData("2026-01-01..2026-01-31", "2026-01-01", "2026-02-01")]
    [InlineData(">2026-06-30", "2026-07-01", null)]
    [InlineData("<2026-06-30", null, "2026-06-30")]
    public void Date_filters(string text, string? after, string? before)
    {
        Assert.True(SearchQuery.TryParseDateFilter(text, Now, out var a, out var b));
        Assert.Equal(after is null ? null : DateTime.Parse(after, System.Globalization.CultureInfo.InvariantCulture), a);
        Assert.Equal(before is null ? null : DateTime.Parse(before, System.Globalization.CultureInfo.InvariantCulture), b);
    }

    [Fact]
    public void Parent_folder_drive_hidden_and_attribute_filters()
    {
        var inFolder = SearchQuery.Parse("in:invoices", Now);
        Assert.True(Matches(inFolder, "a.pdf", parent: @"D:\Work\Invoices\2026"));
        Assert.False(Matches(inFolder, "a.pdf", parent: @"D:\Work\Receipts"));

        var drive = SearchQuery.Parse("drive:d", Now);
        Assert.True(Matches(drive, "a.txt", parent: @"D:\x"));
        Assert.False(Matches(drive, "a.txt", parent: @"C:\x"));

        var hidden = SearchQuery.Parse("hidden:yes", Now);
        Assert.True(hidden.NeedsHiddenItems);
        Assert.True(Matches(hidden, "h.txt", attributes: FileAttributes.Hidden));
        Assert.False(Matches(hidden, "v.txt"));

        var readOnly = SearchQuery.Parse("attr:readonly,-archive", Now);
        Assert.True(Matches(readOnly, "r.txt", attributes: FileAttributes.ReadOnly));
        Assert.False(Matches(readOnly, "r.txt", attributes: FileAttributes.ReadOnly | FileAttributes.Archive));
    }

    [Fact]
    public void Unknown_filters_produce_warnings_but_the_rest_runs()
    {
        var q = SearchQuery.Parse("kind:spaceship report size:big", Now);
        Assert.Equal(2, q.Warnings.Count);
        Assert.Single(q.NamePatterns);
    }

    [Fact]
    public void Drive_path_is_not_mistaken_for_a_filter()
    {
        var q = SearchQuery.Parse(@"C:\Temp", Now);
        Assert.Single(q.NamePatterns);
        Assert.Empty(q.Warnings);
    }

    [Fact]
    public void WithFilter_replaces_one_filter_and_keeps_the_rest()
    {
        Assert.Equal("report size:>10MB", SearchQuery.WithFilter("report size:<1MB", ["size"], "size:>10MB"));
        Assert.Equal("report", SearchQuery.WithFilter("report >500MB", ["size"], null));
        Assert.Equal("report kind:pdf", SearchQuery.WithFilter("report kind:image", ["kind", "ext"], "kind:pdf"));
        // Everyday words become explicit filters first, so the new kind replaces "PDFs".
        Assert.Equal("modified:thismonth kind:image", SearchQuery.WithFilter("PDFs this month", ["kind", "ext"], "kind:image"));
        Assert.Equal("thismonth", SearchQuery.FilterValue("report modified:thismonth", "modified", "date"));
    }

    [Fact]
    public void FilterValue_reads_chip_values_from_any_spelling()
    {
        // Bare sizes and natural phrases both show up on the chips.
        Assert.Equal(">500MB", SearchQuery.FilterValue("report >500MB", "size"));
        Assert.Equal(">500mb", SearchQuery.FilterValue("videos >500MB", "size"), ignoreCase: true);
        Assert.Equal("pdf", SearchQuery.FilterValue("PDFs this month", "kind"));
        Assert.Equal("thismonth", SearchQuery.FilterValue("PDFs this month", "modified"));
        Assert.Equal("quarterly report", SearchQuery.FilterValue("content:\"quarterly report\" kind:docx", "content"));
        Assert.Null(SearchQuery.FilterValue("report", "kind"));
    }

    [Fact]
    public void Clearing_every_filter_keeps_only_the_words()
    {
        string[] all = ["kind", "ext", "type", "size", "modified", "created", "content", "hidden", "attr", "in", "drive"];
        Assert.Equal("budget", SearchQuery.WithFilter("budget kind:pdf >1MB modified:lastyear content:tax hidden:no", all, null));
        Assert.True(SearchQuery.Parse(SearchQuery.WithFilter("kind:pdf", all, null)).IsEmpty);
    }
}
