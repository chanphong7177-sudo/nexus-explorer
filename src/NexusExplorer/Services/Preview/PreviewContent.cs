using Microsoft.UI.Xaml.Media;
using Windows.Data.Pdf;
using Windows.Storage;

namespace NexusExplorer.Services.Preview;

/// <summary>
/// What the preview pane shows for one selected item. Each subtype maps to one visual in
/// <c>InspectorView</c>. Extra metadata found while building the preview (image size, duration,
/// artist, ...) travels in <see cref="Details"/> and is appended to the properties list.
/// </summary>
public abstract record PreviewContent
{
    public IReadOnlyList<MetadataRow> Details { get; init; } = [];
}

/// <summary>Nothing to preview (multi-selection, app pages, unsupported or unreadable files).</summary>
public sealed record NoPreview(string? Reason = null) : PreviewContent
{
    public static readonly NoPreview Instance = new();
}

/// <summary>A decoded picture: photos, screenshots, icons, animated GIFs, SVG.</summary>
public sealed record ImagePreview(ImageSource Image, int PixelWidth, int PixelHeight) : PreviewContent;

/// <summary>The start of a text or source file.</summary>
public sealed record TextPreview(string Text, string Language, string EncodingName, int LineCount, bool IsTruncated) : PreviewContent;

/// <summary>A PDF document. Pages are rendered on demand by <see cref="IPreviewService.RenderPdfPageAsync"/>.</summary>
public sealed record PdfPreview(PdfDocument Document, uint PageCount) : PreviewContent;

/// <summary>Audio or video, played inline with transport controls.</summary>
public sealed record MediaPreview(StorageFile File, bool IsVideo, ImageSource? Poster) : PreviewContent;

/// <summary>The entries of a .zip archive, read without extracting anything.</summary>
public sealed record ArchivePreview(IReadOnlyList<ArchiveEntryInfo> Entries, int TotalEntries, long UncompressedBytes, long CompressedBytes) : PreviewContent;

/// <summary>The first entries of a folder.</summary>
public sealed record FolderPreview(IReadOnlyList<FolderEntryInfo> Entries, int TotalEntries, bool IsCountCapped) : PreviewContent;

/// <summary>A shell thumbnail for types without a native previewer (Office documents, PSD, RAW, ...).</summary>
public sealed record ThumbnailPreview(ImageSource Image) : PreviewContent;

public sealed record ArchiveEntryInfo(string Path, bool IsFolder, long SizeBytes, string Glyph)
{
    public string SizeText => IsFolder ? string.Empty : Format.Bytes(SizeBytes);
}

public sealed record FolderEntryInfo(string Name, bool IsFolder, string Glyph);
