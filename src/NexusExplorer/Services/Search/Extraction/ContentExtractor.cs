using System.IO.Compression;
using System.Text;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace NexusExplorer.Services.Search.Extraction;

/// <summary>Why a file's text was or was not read.</summary>
public enum ExtractionStatus
{
    Ok,
    /// <summary>The file type has no text reader (images, legacy .doc, ...).</summary>
    Unsupported,
    /// <summary>Bigger than the size limit for its type.</summary>
    TooLarge,
    /// <summary>A cloud file that is not on this PC. Reading it would download it, so it is skipped.</summary>
    OnlineOnly,
    /// <summary>Password protected or encrypted.</summary>
    Protected,
    /// <summary>Damaged, locked by another program, or not readable.</summary>
    Failed,
}

public sealed record ExtractionResult(ExtractionStatus Status, string Text, string? Error = null)
{
    public static ExtractionResult Skipped(ExtractionStatus status, string? error = null) => new(status, string.Empty, error);
}

/// <summary>
/// Reads the plain text of files for full-text search. Everything runs locally and offline:
/// text and source files directly, PDF through PdfPig, Word / Excel / PowerPoint (and OpenDocument)
/// by reading the XML inside the ZIP container. Nothing is uploaded or sent anywhere.
/// </summary>
public sealed class ContentExtractor
{
    /// <summary>Most characters kept per file. Enough for long documents, bounded for the index.</summary>
    public const int DefaultMaxChars = 2_000_000;

    // Windows sets these on cloud placeholders (OneDrive "online-only"); opening the file would download it.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".xml", ".xaml", ".html", ".htm", ".css", ".scss",
        ".js", ".mjs", ".ts", ".tsx", ".jsx", ".cs", ".c", ".h", ".cpp", ".hpp", ".java", ".kt", ".go", ".rs", ".py",
        ".rb", ".php", ".lua", ".sh", ".ps1", ".psm1", ".bat", ".cmd", ".sql", ".yml", ".yaml", ".toml", ".ini", ".cfg",
        ".config", ".csproj", ".props", ".targets", ".sln", ".slnx", ".svg", ".srt", ".vtt", ".tex", ".rst", ".env", ".gitignore",
        ".rtf",
    };

    private static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".xltx", ".pptx", ".pptm", ".potx", ".odt", ".ods", ".odp",
    };

    public static ContentExtractor Default { get; } = new();

    public long MaxTextFileBytes { get; init; } = 32L * 1024 * 1024;
    public long MaxPdfBytes { get; init; } = 200L * 1024 * 1024;
    public long MaxOfficeBytes { get; init; } = 200L * 1024 * 1024;

    /// <summary>Most uncompressed XML read from one Office file, so a crafted ZIP cannot exhaust memory.</summary>
    public long MaxOfficeXmlBytes { get; init; } = 256L * 1024 * 1024;

    public int MaxPdfPages { get; init; } = 3_000;

    public static bool IsTextExtension(string extension) => TextExtensions.Contains(extension);

    public static bool IsSupported(string extension) =>
        TextExtensions.Contains(extension) || OfficeExtensions.Contains(extension) || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for cloud placeholders whose data is not on this PC.</summary>
    public static bool IsOnlineOnly(FileAttributes attributes) =>
        (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;

    public long SizeLimit(string extension) =>
        extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? MaxPdfBytes
        : OfficeExtensions.Contains(extension) ? MaxOfficeBytes
        : MaxTextFileBytes;

    /// <summary>Reads the text of <paramref name="path"/>. Never throws for file problems; check <see cref="ExtractionResult.Status"/>.</summary>
    public ExtractionResult Extract(string path, int maxChars = DefaultMaxChars, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(path);
        if (!IsSupported(extension))
        {
            return ExtractionResult.Skipped(ExtractionStatus.Unsupported);
        }

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                return ExtractionResult.Skipped(ExtractionStatus.Failed, "File not found.");
            }

            if (IsOnlineOnly(info.Attributes))
            {
                return ExtractionResult.Skipped(ExtractionStatus.OnlineOnly);
            }

            if (info.Length > SizeLimit(extension))
            {
                return ExtractionResult.Skipped(ExtractionStatus.TooLarge);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ExtractionResult.Skipped(ExtractionStatus.Failed, ex.Message);
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
            var text = extension.ToLowerInvariant() switch
            {
                ".pdf" => ReadPdf(stream, maxChars, cancellationToken),
                var e when OfficeExtensions.Contains(e) => ReadOffice(stream, e, maxChars, cancellationToken),
                ".rtf" => ReadRtf(stream, maxChars, cancellationToken),
                _ => ReadText(stream, maxChars, cancellationToken),
            };
            return new ExtractionResult(ExtractionStatus.Ok, text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PdfDocumentEncryptedException)
        {
            return ExtractionResult.Skipped(ExtractionStatus.Protected, "The PDF is password protected.");
        }
        catch (ProtectedDocumentException ex)
        {
            return ExtractionResult.Skipped(ExtractionStatus.Protected, ex.Message);
        }
        catch (Exception ex)
        {
            // Damaged files are common in real folders; report and move on.
            return ExtractionResult.Skipped(ExtractionStatus.Failed, ex.Message);
        }
    }

    // ----- Plain text --------------------------------------------------------------------------

    private static string ReadText(Stream stream, int maxChars, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 64 * 1024);
        var builder = new StringBuilder();
        var buffer = new char[64 * 1024];
        int read;
        while (builder.Length < maxChars && (read = reader.Read(buffer, 0, Math.Min(buffer.Length, maxChars - builder.Length))) > 0)
        {
            ct.ThrowIfCancellationRequested();
            builder.Append(buffer, 0, read);
        }

        return builder.ToString();
    }

    /// <summary>Very small RTF reader: drops control words and groups, keeps the visible text.</summary>
    private static string ReadRtf(Stream stream, int maxChars, CancellationToken ct)
    {
        var raw = ReadText(stream, maxChars * 2, ct);
        var builder = new StringBuilder(Math.Min(raw.Length, maxChars));
        var depthSkip = 0;
        var depth = 0;
        for (var i = 0; i < raw.Length && builder.Length < maxChars; i++)
        {
            var c = raw[i];
            switch (c)
            {
                case '{':
                    depth++;
                    // Destinations like {\*\... } or font tables hold no visible text.
                    if (i + 2 < raw.Length && raw[i + 1] == '\\' && (raw[i + 2] == '*' || IsControlWordAt(raw, i + 1, "fonttbl") || IsControlWordAt(raw, i + 1, "colortbl") || IsControlWordAt(raw, i + 1, "stylesheet") || IsControlWordAt(raw, i + 1, "info") || IsControlWordAt(raw, i + 1, "pict")))
                    {
                        depthSkip = depthSkip == 0 ? depth : depthSkip;
                    }

                    break;
                case '}':
                    if (depthSkip == depth)
                    {
                        depthSkip = 0;
                    }

                    depth--;
                    break;
                case '\\':
                    var start = i + 1;
                    if (start < raw.Length && !char.IsAsciiLetter(raw[start]))
                    {
                        if (depthSkip == 0 && raw[start] is '\\' or '{' or '}')
                        {
                            builder.Append(raw[start]);
                        }

                        i = start;
                        break;
                    }

                    var end = start;
                    while (end < raw.Length && char.IsAsciiLetter(raw[end]))
                    {
                        end++;
                    }

                    var word = raw[start..end];
                    while (end < raw.Length && (char.IsAsciiDigit(raw[end]) || raw[end] == '-'))
                    {
                        end++;
                    }

                    if (end < raw.Length && raw[end] == ' ')
                    {
                        end++;
                    }

                    if (depthSkip == 0 && word is "par" or "line" or "row" or "cell" or "tab")
                    {
                        builder.Append(word == "tab" || word == "cell" ? '\t' : '\n');
                    }

                    i = end - 1;
                    break;
                case '\r' or '\n':
                    break;
                default:
                    if (depthSkip == 0)
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static bool IsControlWordAt(string text, int backslash, string word) =>
        string.CompareOrdinal(text, backslash + 1, word, 0, word.Length) == 0;

    // ----- PDF ---------------------------------------------------------------------------------

    private string ReadPdf(Stream stream, int maxChars, CancellationToken ct)
    {
        var builder = new StringBuilder();
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        var pages = Math.Min(document.NumberOfPages, MaxPdfPages);
        for (var number = 1; number <= pages && builder.Length < maxChars; number++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var page = document.GetPage(number);
                var text = ContentOrderTextExtractor.GetText(page);
                builder.Append(text.AsSpan(0, Math.Min(text.Length, maxChars - builder.Length))).Append('\n');
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not PdfDocumentEncryptedException)
            {
                // One broken page should not lose the rest of the document.
            }
        }

        return builder.ToString();
    }

    // ----- Office Open XML / OpenDocument ------------------------------------------------------

    private sealed class ProtectedDocumentException(string message) : Exception(message);

    private string ReadOffice(Stream stream, string extension, int maxChars, CancellationToken ct)
    {
        // Encrypted Office files are not ZIPs but OLE compound files (D0 CF 11 E0).
        Span<byte> header = stackalloc byte[4];
        var headerRead = stream.ReadAtLeast(header, 4, throwOnEndOfStream: false);
        stream.Position = 0;
        if (headerRead == 4 && header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0)
        {
            throw new ProtectedDocumentException("The document is password protected or in an old binary format.");
        }

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var builder = new StringBuilder();
        long budget = MaxOfficeXmlBytes;

        IEnumerable<ZipArchiveEntry> Parts(Func<string, bool> filter) =>
            zip.Entries.Where(e => filter(e.FullName)).OrderBy(e => NaturalPartOrder(e.FullName));

        switch (extension.ToLowerInvariant())
        {
            case ".docx" or ".docm" or ".dotx":
                foreach (var part in Parts(n => n is "word/document.xml" or "word/footnotes.xml" or "word/endnotes.xml" or "word/comments.xml"
                             || (n.StartsWith("word/header", StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.Ordinal))
                             || (n.StartsWith("word/footer", StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.Ordinal))))
                {
                    ReadWordPart(part, builder, maxChars, ref budget, ct);
                }

                break;

            case ".xlsx" or ".xlsm" or ".xltx":
                foreach (var part in Parts(n => n == "xl/sharedStrings.xml"
                             || (n.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.Ordinal))))
                {
                    ReadSpreadsheetPart(part, builder, maxChars, ref budget, ct);
                }

                break;

            case ".pptx" or ".pptm" or ".potx":
                foreach (var part in Parts(n => (n.StartsWith("ppt/slides/slide", StringComparison.Ordinal) || n.StartsWith("ppt/notesSlides/notesSlide", StringComparison.Ordinal))
                             && n.EndsWith(".xml", StringComparison.Ordinal)))
                {
                    ReadElementText(part, builder, maxChars, ref budget, ct, textElement: "t", paragraphElement: "p");
                }

                break;

            default: // OpenDocument: all text lives in content.xml
                foreach (var part in Parts(n => n == "content.xml"))
                {
                    ReadElementText(part, builder, maxChars, ref budget, ct, textElement: null, paragraphElement: "p");
                }

                break;
        }

        return builder.ToString();
    }

    /// <summary>Sorts "slide2.xml" before "slide10.xml".</summary>
    private static string NaturalPartOrder(string name)
    {
        var digits = new string(name.Where(char.IsAsciiDigit).ToArray());
        return $"{new string(name.Where(c => !char.IsAsciiDigit(c)).ToArray())}{digits.PadLeft(8, '0')}";
    }

    private static XmlReader OpenXml(ZipArchiveEntry entry, ref long budget)
    {
        if (entry.Length > budget)
        {
            throw new InvalidDataException("The document's XML is larger than the limit for indexing.");
        }

        budget -= entry.Length;
        return XmlReader.Create(entry.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
            CloseInput = true,
        });
    }

    private static void ReadWordPart(ZipArchiveEntry entry, StringBuilder builder, int maxChars, ref long budget, CancellationToken ct)
    {
        using var reader = OpenXml(entry, ref budget);
        var inText = false;
        while (reader.Read() && builder.Length < maxChars)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    switch (reader.LocalName)
                    {
                        case "t" or "delText" when !reader.IsEmptyElement: inText = reader.LocalName == "t"; break;
                        case "tab": builder.Append('\t'); break;
                        case "br" or "cr": builder.Append('\n'); break;
                    }

                    break;
                case XmlNodeType.EndElement:
                    if (reader.LocalName is "t" or "delText")
                    {
                        inText = false;
                    }
                    else if (reader.LocalName == "p")
                    {
                        builder.Append('\n');
                        ct.ThrowIfCancellationRequested();
                    }

                    break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when inText:
                    Append(builder, reader.Value, maxChars);
                    break;
            }
        }
    }

    private static void ReadSpreadsheetPart(ZipArchiveEntry entry, StringBuilder builder, int maxChars, ref long budget, CancellationToken ct)
    {
        using var reader = OpenXml(entry, ref budget);
        var sharedStrings = entry.FullName == "xl/sharedStrings.xml";
        var capture = false;
        string? cellType = null;
        var rows = 0;
        while (reader.Read() && builder.Length < maxChars)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    switch (reader.LocalName)
                    {
                        case "c":
                            cellType = reader.GetAttribute("t");
                            break;
                        case "t" when !reader.IsEmptyElement:
                            capture = true; // shared or inline string
                            break;
                        case "v" when !sharedStrings && !reader.IsEmptyElement:
                            // Shared-string cells hold an index here; their text comes from sharedStrings.xml.
                            capture = cellType is not "s";
                            break;
                    }

                    break;
                case XmlNodeType.EndElement:
                    switch (reader.LocalName)
                    {
                        case "t" or "v":
                            if (capture)
                            {
                                builder.Append(' ');
                            }

                            capture = false;
                            break;
                        case "si" or "row":
                            builder.Append('\n');
                            if (++rows % 256 == 0)
                            {
                                ct.ThrowIfCancellationRequested();
                            }

                            break;
                    }

                    break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace when capture:
                    Append(builder, reader.Value, maxChars);
                    break;
            }
        }
    }

    /// <summary>Collects text nodes (inside <paramref name="textElement"/> when set) with a line break after each paragraph.</summary>
    private static void ReadElementText(ZipArchiveEntry entry, StringBuilder builder, int maxChars, ref long budget, CancellationToken ct, string? textElement, string paragraphElement)
    {
        using var reader = OpenXml(entry, ref budget);
        var depthInText = 0;
        while (reader.Read() && builder.Length < maxChars)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when textElement is not null && reader.LocalName == textElement && !reader.IsEmptyElement:
                    depthInText++;
                    break;
                case XmlNodeType.Element when reader.LocalName is "tab" or "s":
                    builder.Append(' ');
                    break;
                case XmlNodeType.Element when reader.LocalName is "br" or "line-break":
                    builder.Append('\n');
                    break;
                case XmlNodeType.EndElement when textElement is not null && reader.LocalName == textElement:
                    depthInText--;
                    break;
                case XmlNodeType.EndElement when reader.LocalName == paragraphElement:
                    builder.Append('\n');
                    ct.ThrowIfCancellationRequested();
                    break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace when textElement is null || depthInText > 0:
                    Append(builder, reader.Value, maxChars);
                    break;
            }
        }
    }

    private static void Append(StringBuilder builder, string value, int maxChars)
    {
        var room = maxChars - builder.Length;
        if (room > 0)
        {
            builder.Append(value.AsSpan(0, Math.Min(value.Length, room)));
        }
    }
}
