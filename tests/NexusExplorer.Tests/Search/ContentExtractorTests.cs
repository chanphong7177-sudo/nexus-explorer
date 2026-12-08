using NexusExplorer.Services.Search.Extraction;

namespace NexusExplorer.Tests.Search;

public sealed class ContentExtractorTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly ContentExtractor _extractor = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Reads_plain_text_with_encoding()
    {
        var path = _temp.Combine("notes.txt");
        File.WriteAllText(path, "Ghi chú tiếng Việt và café", new System.Text.UTF8Encoding(true));
        var result = _extractor.Extract(path);
        Assert.Equal(ExtractionStatus.Ok, result.Status);
        Assert.Contains("tiếng Việt", result.Text);
    }

    [Fact]
    public void Reads_word_documents()
    {
        var path = TestDocuments.Docx(_temp.Combine("letter.docx"), "Quarterly budget", "Signed by Alice & Bob");
        var result = _extractor.Extract(path);
        Assert.Equal(ExtractionStatus.Ok, result.Status);
        Assert.Contains("Quarterly budget", result.Text);
        Assert.Contains("Alice & Bob", result.Text);
    }

    [Fact]
    public void Reads_spreadsheets_shared_inline_and_numbers()
    {
        var path = TestDocuments.Xlsx(_temp.Combine("sheet.xlsx"), ["Invoice INV-2207", "Customer"], "123456.78");
        var result = _extractor.Extract(path);
        Assert.Equal(ExtractionStatus.Ok, result.Status);
        Assert.Contains("INV-2207", result.Text);
        Assert.Contains("123456.78", result.Text);
        Assert.Contains("inline text cell", result.Text);
    }

    [Fact]
    public void Reads_presentations_in_slide_order()
    {
        var slides = Enumerable.Range(1, 11).Select(i => $"Slide number {i}").ToArray();
        var path = TestDocuments.Pptx(_temp.Combine("deck.pptx"), slides);
        var result = _extractor.Extract(path);
        Assert.Equal(ExtractionStatus.Ok, result.Status);
        Assert.True(result.Text.IndexOf("Slide number 2", StringComparison.Ordinal) < result.Text.IndexOf("Slide number 10", StringComparison.Ordinal));
    }

    [Fact]
    public void Reads_pdf_pages()
    {
        var path = TestDocuments.Pdf(_temp.Combine("doc.pdf"), "First page about rockets", "Second page about oceans");
        var result = _extractor.Extract(path);
        Assert.Equal(ExtractionStatus.Ok, result.Status);
        Assert.Contains("rockets", result.Text);
        Assert.Contains("oceans", result.Text);
    }

    [Fact]
    public void Damaged_office_file_fails_without_throwing()
    {
        var path = _temp.File("broken.docx", "this is not a zip file");
        var result = _extractor.Extract(path);
        Assert.Equal(ExtractionStatus.Failed, result.Status);
    }

    [Fact]
    public void Encrypted_office_file_is_reported_as_protected()
    {
        var path = _temp.Combine("secret.docx");
        File.WriteAllBytes(path, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0]);
        Assert.Equal(ExtractionStatus.Protected, _extractor.Extract(path).Status);
    }

    [Fact]
    public void Size_limits_and_unsupported_types()
    {
        var small = new ContentExtractor { MaxTextFileBytes = 10 };
        var path = _temp.File("big.txt", "more than ten bytes of text");
        Assert.Equal(ExtractionStatus.TooLarge, small.Extract(path).Status);
        Assert.Equal(ExtractionStatus.Unsupported, _extractor.Extract(_temp.File("photo.jpg", "x")).Status);
    }

    [Fact]
    public void Text_is_capped_at_max_chars()
    {
        var path = _temp.File("long.txt", new string('a', 10_000));
        Assert.Equal(100, _extractor.Extract(path, maxChars: 100).Text.Length);
    }

    [Fact]
    public void Online_only_attributes_are_detected()
    {
        Assert.True(ContentExtractor.IsOnlineOnly((FileAttributes)0x00400000));
        Assert.True(ContentExtractor.IsOnlineOnly(FileAttributes.Offline));
        Assert.False(ContentExtractor.IsOnlineOnly(FileAttributes.Archive));
    }
}
