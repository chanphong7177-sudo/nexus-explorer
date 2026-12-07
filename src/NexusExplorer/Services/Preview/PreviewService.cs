using System.IO.Compression;
using System.Text;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using FileAttributes = System.IO.FileAttributes;

namespace NexusExplorer.Services.Preview;

/// <summary>Builds the preview for one item. Call from the UI thread (image sources are created there).</summary>
public interface IPreviewService
{
    Task<PreviewContent> GetPreviewAsync(FileItem item, CancellationToken cancellationToken);

    /// <summary>Renders one PDF page (0-based) about <paramref name="width"/> pixels wide.</summary>
    Task<ImageSource?> RenderPdfPageAsync(PdfDocument document, uint pageIndex, uint width, CancellationToken cancellationToken);
}

public sealed class PreviewService(IThumbnailService thumbnails, IAppLogger log) : IPreviewService
{
    /// <summary>Largest file read for a text preview. Only the start of bigger files is shown.</summary>
    private const int MaxTextBytes = 192 * 1024;
    private const int MaxTextLines = 1500;

    /// <summary>Images larger than this are decoded down; the pane is never wider than this.</summary>
    private const int MaxDecodeWidth = 1400;

    private const int MaxArchiveEntries = 300;
    private const int MaxFolderEntries = 40;
    private const int FolderCountCap = 5000;

    // Formats the built-in WIC decoders handle without extra codecs. WebP/HEIC/AVIF are tried too and
    // fall back to the shell thumbnail if the codec from the Store is not installed.
    private static readonly HashSet<string> BitmapExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".jxr", ".wdp", ".webp", ".heic", ".heif", ".avif",
    };

    private static readonly HashSet<string> ExtraTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".csv", ".tsv", ".bat", ".cmd", ".reg", ".env", ".properties", ".gradle", ".dockerfile", ".srt", ".vtt", ".nfo",
        ".targets", ".config", ".manifest", ".resx", ".svg", ".htm", ".xhtml", ".markdown", ".rst", ".tex", ".diff", ".patch",
    };

    public async Task<PreviewContent> GetPreviewAsync(FileItem item, CancellationToken cancellationToken)
    {
        if (item.IsSample)
        {
            return new NoPreview("Sample data has no content to preview.");
        }

        try
        {
            return item.Kind switch
            {
                FileItemKind.Folder => await Task.Run(() => BuildFolderPreview(item.FullPath), cancellationToken),
                FileItemKind.File => await BuildFilePreviewAsync(item, cancellationToken),
                _ => NoPreview.Instance,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return new NoPreview("You don't have permission to read this item.");
        }
        catch (Exception ex)
        {
            log.Warn($"Preview failed for {item.FullPath}: {ex.Message}");
            // Last resort: whatever picture the shell has.
            return await thumbnails.GetAsync(item, 512, cancellationToken) is { } image
                ? new ThumbnailPreview(image)
                : new NoPreview("This file can't be previewed.");
        }
    }

    private async Task<PreviewContent> BuildFilePreviewAsync(FileItem item, CancellationToken ct)
    {
        var extension = item.Extension;

        // Cloud placeholders: reading content would download the file. Show the shell thumbnail only.
        if (IsOnlineOnly(item.FullPath))
        {
            return await thumbnails.GetAsync(item, 512, ct) is { } cloudThumb
                ? new ThumbnailPreview(cloudThumb) { Details = [new("Availability", "Online-only (not downloaded)")] }
                : new NoPreview("Online-only file. Open it to download and view it.");
        }

        if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var svg = new SvgImageSource();
            var file = await StorageFile.GetFileFromPathAsync(item.FullPath);
            using var stream = await file.OpenReadAsync();
            var status = await svg.SetSourceAsync(stream);
            if (status == SvgImageSourceLoadStatus.Success)
            {
                return new ImagePreview(svg, (int)svg.RasterizePixelWidth, (int)svg.RasterizePixelHeight);
            }
        }

        if (BitmapExtensions.Contains(extension))
        {
            if (await TryBuildImagePreviewAsync(item, ct) is { } image)
            {
                return image;
            }
        }

        if (item.Category is FileCategory.Video or FileCategory.Audio)
        {
            return await BuildMediaPreviewAsync(item, ct);
        }

        if (item.Category == FileCategory.Pdf)
        {
            var file = await StorageFile.GetFileFromPathAsync(item.FullPath);
            var document = await PdfDocument.LoadFromFileAsync(file);
            ct.ThrowIfCancellationRequested();
            return new PdfPreview(document, document.PageCount)
            {
                Details = [new("Pages", document.PageCount.ToString("N0"))],
            };
        }

        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".nupkg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".vsix", StringComparison.OrdinalIgnoreCase))
        {
            return await Task.Run(() => BuildArchivePreview(item.FullPath), ct);
        }

        if (item.Category is FileCategory.Text or FileCategory.Code || ExtraTextExtensions.Contains(extension) || string.IsNullOrEmpty(extension))
        {
            if (await Task.Run(() => TryBuildTextPreview(item.FullPath, extension, ct), ct) is { } text)
            {
                return text;
            }
        }

        return await thumbnails.GetAsync(item, 512, ct) is { } thumb
            ? new ThumbnailPreview(thumb)
            : new NoPreview("No preview available for this file type.");
    }

    // ----- Images ---------------------------------------------------------------------------

    private async Task<PreviewContent?> TryBuildImagePreviewAsync(FileItem item, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(item.FullPath);
        var details = new List<MetadataRow>();
        uint width = 0, height = 0;

        try
        {
            var props = await file.Properties.GetImagePropertiesAsync();
            width = props.Width;
            height = props.Height;
            if (width > 0 && height > 0)
            {
                details.Add(new("Dimensions", $"{width:N0} × {height:N0} pixels"));
            }

            if (props.DateTaken.Year > 1601)
            {
                details.Add(new("Date taken", Format.LongDate(props.DateTaken)));
            }

            var camera = string.Join(' ', new[] { props.CameraManufacturer, props.CameraModel }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (camera.Length > 0)
            {
                details.Add(new("Camera", camera));
            }
        }
        catch (Exception ex)
        {
            log.Warn($"No image properties for {item.FullPath}: {ex.Message}");
        }

        ct.ThrowIfCancellationRequested();

        try
        {
            var bitmap = new BitmapImage();
            if (width > MaxDecodeWidth)
            {
                // Decode a big photo at pane size instead of full resolution (a 48 MP photo is ~190 MB raw).
                bitmap.DecodePixelWidth = MaxDecodeWidth;
                bitmap.DecodePixelType = DecodePixelType.Physical;
            }

            using var stream = await file.OpenReadAsync();
            await bitmap.SetSourceAsync(stream);
            ct.ThrowIfCancellationRequested();
            return new ImagePreview(bitmap, (int)(width > 0 ? width : (uint)bitmap.PixelWidth), (int)(height > 0 ? height : (uint)bitmap.PixelHeight))
            {
                Details = details,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Usually a missing codec (HEIC/WebP/AVIF extensions not installed). The shell may still have a thumbnail.
            log.Warn($"Could not decode {item.FullPath}: {ex.Message}");
            return await thumbnails.GetAsync(item, 512, ct) is { } thumb
                ? new ThumbnailPreview(thumb) { Details = details }
                : null;
        }
    }

    // ----- Audio and video -------------------------------------------------------------------

    private async Task<PreviewContent> BuildMediaPreviewAsync(FileItem item, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(item.FullPath);
        var isVideo = item.Category == FileCategory.Video;
        var details = new List<MetadataRow>();

        try
        {
            if (isVideo)
            {
                var video = await file.Properties.GetVideoPropertiesAsync();
                if (video.Duration > TimeSpan.Zero)
                {
                    details.Add(new("Duration", FormatDuration(video.Duration)));
                }

                if (video.Width > 0 && video.Height > 0)
                {
                    details.Add(new("Resolution", $"{video.Width:N0} × {video.Height:N0}"));
                }

                if (video.Bitrate > 0)
                {
                    details.Add(new("Bit rate", $"{video.Bitrate / 1000:N0} kbps"));
                }
            }
            else
            {
                var music = await file.Properties.GetMusicPropertiesAsync();
                AddIfAny(details, "Title", music.Title);
                AddIfAny(details, "Artist", string.IsNullOrWhiteSpace(music.Artist) ? music.AlbumArtist : music.Artist);
                AddIfAny(details, "Album", music.Album);
                if (music.Year > 0)
                {
                    details.Add(new("Year", music.Year.ToString()));
                }

                if (music.Duration > TimeSpan.Zero)
                {
                    details.Add(new("Duration", FormatDuration(music.Duration)));
                }

                if (music.Bitrate > 0)
                {
                    details.Add(new("Bit rate", $"{music.Bitrate / 1000:N0} kbps"));
                }
            }
        }
        catch (Exception ex)
        {
            log.Warn($"No media properties for {item.FullPath}: {ex.Message}");
        }

        ct.ThrowIfCancellationRequested();
        var poster = await thumbnails.GetAsync(item, 512, ct);
        return new MediaPreview(file, isVideo, poster) { Details = details };
    }

    // ----- PDF ----------------------------------------------------------------------------------

    public async Task<ImageSource?> RenderPdfPageAsync(PdfDocument document, uint pageIndex, uint width, CancellationToken cancellationToken)
    {
        if (pageIndex >= document.PageCount)
        {
            return null;
        }

        try
        {
            using var page = document.GetPage(pageIndex);
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions
            {
                DestinationWidth = width,
                BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
            });
            cancellationToken.ThrowIfCancellationRequested();

            var bitmap = new BitmapImage();
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            log.Warn($"Could not render PDF page {pageIndex + 1}: {ex.Message}");
            return null;
        }
    }

    // ----- Text -----------------------------------------------------------------------------------

    private static TextPreview? TryBuildTextPreview(string path, string extension, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        var total = stream.Length;
        var buffer = new byte[(int)Math.Min(total, MaxTextBytes)];
        var read = 0;
        while (read < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        var (text, encodingName) = Decode(buffer.AsSpan(0, read));
        if (text is null)
        {
            return null; // binary
        }

        var truncated = read < total;
        var lines = text.Split('\n');
        if (lines.Length > MaxTextLines)
        {
            text = string.Join('\n', lines, 0, MaxTextLines);
            truncated = true;
        }
        else if (truncated && lines.Length > 1)
        {
            // Don't end on a half line.
            text = string.Join('\n', lines, 0, lines.Length - 1);
        }

        return new TextPreview(text.Replace("\r", string.Empty).Replace("\t", "    "), LanguageFor(extension), encodingName, Math.Min(lines.Length, MaxTextLines), truncated)
        {
            Details = [new("Encoding", encodingName), new("Lines", truncated ? $"{Math.Min(lines.Length, MaxTextLines):N0}+ (preview)" : lines.Length.ToString("N0"))],
        };
    }

    /// <summary>Decodes text with BOM detection, strict UTF-8, then Windows-1252/Latin-1. Null when it looks binary.</summary>
    private static (string? Text, string EncodingName) Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return (string.Empty, "UTF-8");
        }

        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            return (Encoding.UTF8.GetString(bytes[3..]), "UTF-8 with BOM");
        }

        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            return (Encoding.Unicode.GetString(bytes[2..]), "UTF-16 LE");
        }

        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF }))
        {
            return (Encoding.BigEndianUnicode.GetString(bytes[2..]), "UTF-16 BE");
        }

        // NUL bytes in the first 8 KB: a binary file, not text.
        if (bytes[..Math.Min(bytes.Length, 8192)].Contains((byte)0))
        {
            return (null, string.Empty);
        }

        try
        {
            // A multi-byte character may be cut at the end of the buffer; ignore up to 3 trailing bytes.
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            for (var trim = 0; trim <= 3 && trim < bytes.Length; trim++)
            {
                try
                {
                    return (strict.GetString(bytes[..^trim]), "UTF-8");
                }
                catch (DecoderFallbackException) when (trim < 3)
                {
                }
            }
        }
        catch (DecoderFallbackException)
        {
        }

        return (Encoding.Latin1.GetString(bytes), "Western (Latin-1)");
    }

    private static string LanguageFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".cs" => "C#",
        ".xaml" or ".xml" or ".csproj" or ".props" or ".targets" or ".config" or ".resx" or ".manifest" => "XML",
        ".json" => "JSON",
        ".js" or ".mjs" or ".jsx" => "JavaScript",
        ".ts" or ".tsx" => "TypeScript",
        ".py" => "Python",
        ".html" or ".htm" or ".xhtml" => "HTML",
        ".css" or ".scss" => "CSS",
        ".md" or ".markdown" => "Markdown",
        ".ps1" or ".psm1" => "PowerShell",
        ".sql" => "SQL",
        ".yml" or ".yaml" => "YAML",
        ".csv" or ".tsv" => "CSV",
        ".c" or ".h" => "C",
        ".cpp" or ".hpp" => "C++",
        ".java" => "Java",
        ".go" => "Go",
        ".rs" => "Rust",
        ".sh" => "Shell",
        ".bat" or ".cmd" => "Batch",
        _ => "Plain text",
    };

    // ----- Archives and folders ------------------------------------------------------------------

    private static PreviewContent BuildArchivePreview(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entries = new List<ArchiveEntryInfo>();
        long uncompressed = 0, compressed = 0;
        var total = 0;
        foreach (var entry in archive.Entries)
        {
            total++;
            uncompressed += entry.Length;
            compressed += entry.CompressedLength;
            if (entries.Count < MaxArchiveEntries)
            {
                var isFolder = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                var category = isFolder ? FileCategory.Folder : FileTypeRegistry.Describe(Path.GetExtension(entry.Name)).Category;
                entries.Add(new ArchiveEntryInfo(entry.FullName.TrimEnd('/', '\\'), isFolder, entry.Length, FileVisuals.Glyph(category)));
            }
        }

        // Folders first, then by path, like a file list.
        entries.Sort((a, b) => a.IsFolder != b.IsFolder ? (a.IsFolder ? -1 : 1) : string.Compare(a.Path, b.Path, StringComparison.CurrentCultureIgnoreCase));

        var details = new List<MetadataRow> { new("Entries", total.ToString("N0")), new("Unpacked size", Format.Bytes(uncompressed)) };
        if (uncompressed > 0)
        {
            details.Add(new("Compression", $"{100.0 * (1 - (double)compressed / uncompressed):0}% smaller"));
        }

        return new ArchivePreview(entries, total, uncompressed, compressed) { Details = details };
    }

    private static PreviewContent BuildFolderPreview(string path)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var directory = new DirectoryInfo(path);
        var entries = new List<FolderEntryInfo>();
        var total = 0;
        foreach (var info in directory.EnumerateFileSystemInfos("*", options))
        {
            if (++total > FolderCountCap)
            {
                break;
            }

            if (entries.Count < MaxFolderEntries)
            {
                var isFolder = info is DirectoryInfo;
                var category = isFolder ? FileCategory.Folder : FileTypeRegistry.Describe(info.Extension).Category;
                entries.Add(new FolderEntryInfo(info.Name, isFolder, FileVisuals.Glyph(category)));
            }
        }

        entries.Sort((a, b) => a.IsFolder != b.IsFolder ? (a.IsFolder ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return new FolderPreview(entries, Math.Min(total, FolderCountCap), total > FolderCountCap);
    }

    // ----- Helpers ---------------------------------------------------------------------------------

    private static bool IsOnlineOnly(string path)
    {
        try
        {
            const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Offline | RecallOnDataAccess)) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss") : duration.ToString(@"m\:ss");

    private static void AddIfAny(List<MetadataRow> rows, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            rows.Add(new(label, value));
        }
    }
}
